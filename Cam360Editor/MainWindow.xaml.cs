using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Cam360Editor.Models;
using Cam360Editor.Services;
using Cam360Editor.Utilities;
using Microsoft.Win32;

namespace Cam360Editor;

public partial class MainWindow : Window
{
    private const double SegmentEdgeEpsilonSeconds = 0.01;
    private readonly ObservableCollection<ClipSegment> _segments = [];
    private readonly ObservableCollection<OrientationKeyframe> _keyframes = [];
    private readonly DispatcherTimer _playbackTimer;

    private string? _sourceFilePath;
    private string? _previewFilePath;
    private double _sourceDurationSeconds;
    private bool _isScrubbingPlayhead;
    private bool _isProgrammaticPlayheadUpdate;
    private bool _isBusy;

    public MainWindow()
    {
        InitializeComponent();

        SegmentListView.ItemsSource = _segments;
        KeyframeGrid.ItemsSource = _keyframes;
        EffectModeCombo.ItemsSource = Enum.GetValues<EffectMode>();
        EffectModeCombo.SelectedItem = EffectMode.Regular360;

        _playbackTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _playbackTimer.Tick += PlaybackTimerOnTick;
        _playbackTimer.Start();

        ResetKeyframes();
        RefreshTimelineLabels();
        RefreshControlState();
    }

    private void PlaybackTimerOnTick(object? sender, EventArgs e)
    {
        if (_isBusy || _isScrubbingPlayhead || _sourceFilePath is null || PreviewPlayer.Source is null)
        {
            return;
        }

        UpdatePlayheadUi(PreviewPlayer.Position.TotalSeconds, seekPlayer: false);
    }

    private async void ImportButton_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open 360 Video Clip",
            Filter = "Video Files|*.mp4;*.mov;*.mkv;*.avi;*.m4v|All Files|*.*"
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            SetBusy(true, "Loading clip and preparing preview...");

            var probedDuration = await ProbeDurationSecondsAsync(dialog.FileName);
            _sourceFilePath = dialog.FileName;
            _sourceDurationSeconds = Math.Max(0, probedDuration ?? 0);
            _previewFilePath = await CreatePreviewProxyAsync(_sourceFilePath);
            var previewSource = _previewFilePath ?? _sourceFilePath;

            PreviewPlayer.Stop();
            PreviewPlayer.Source = new Uri(previewSource);

            SourceFileText.Text = _previewFilePath is not null
                ? $"{_sourceFilePath}{Environment.NewLine}Preview Source: Proxy (H.264 compatibility preview)"
                : $"{_sourceFilePath}{Environment.NewLine}Preview Source: Original clip stream";
            SourceDurationText.Text = $"Source Duration: {TimeFormatter.FormatTime(_sourceDurationSeconds)}";
            PlayheadSlider.Minimum = 0;
            PlayheadSlider.Maximum = Math.Max(1, _sourceDurationSeconds);
            UpdatePlayheadUi(0, seekPlayer: false);

            if (_sourceDurationSeconds > 0)
            {
                ResetSegments();
            }
            else
            {
                _segments.Clear();
                RefreshTimelineLabels();
            }

            ResetKeyframes();
            SetStatus(_previewFilePath is null
                ? "Clip loaded. If preview remains black, install ffmpeg to enable auto proxy preview."
                : "Clip loaded with compatibility preview.");
            ExportLogText.Text = _previewFilePath is null
                ? "Ready. Proxy preview unavailable (ffmpeg not found or proxy build failed)."
                : "Ready. Proxy preview generated successfully.";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void PreviewPlayer_OnMediaOpened(object sender, RoutedEventArgs e)
    {
        if (_sourceDurationSeconds > 0)
        {
            ApplySourceHintsFromOpenedMedia();
            return;
        }

        if (!PreviewPlayer.NaturalDuration.HasTimeSpan)
        {
            return;
        }

        _sourceDurationSeconds = PreviewPlayer.NaturalDuration.TimeSpan.TotalSeconds;
        SourceDurationText.Text = $"Source Duration: {TimeFormatter.FormatTime(_sourceDurationSeconds)}";
        PlayheadSlider.Maximum = _sourceDurationSeconds;
        ResetSegments();
        ApplySourceHintsFromOpenedMedia();
        RefreshControlState();
    }

    private void PreviewPlayer_OnMediaEnded(object sender, RoutedEventArgs e)
    {
        UpdatePlayheadUi(0, seekPlayer: true);
    }

    private void PlayButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureClipLoaded())
        {
            return;
        }

        PreviewPlayer.Play();
        SetStatus("Preview playing.");
    }

    private void PauseButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureClipLoaded())
        {
            return;
        }

        PreviewPlayer.Pause();
        SetStatus("Preview paused.");
    }

    private void StopButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureClipLoaded())
        {
            return;
        }

        PreviewPlayer.Stop();
        UpdatePlayheadUi(0, seekPlayer: false);
        SetStatus("Preview stopped.");
    }

    private void PlayheadSlider_OnPreviewMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _isScrubbingPlayhead = true;
    }

    private void PlayheadSlider_OnPreviewMouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _isScrubbingPlayhead = false;
        UpdatePlayheadUi(PlayheadSlider.Value, seekPlayer: true);
    }

    private void PlayheadSlider_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isProgrammaticPlayheadUpdate)
        {
            return;
        }

        var clamped = Math.Clamp(PlayheadSlider.Value, 0, Math.Max(_sourceDurationSeconds, 0));
        PlayheadText.Text = $"Playhead: {TimeFormatter.FormatTime(clamped)}";

        if (_isScrubbingPlayhead)
        {
            return;
        }

        if (PreviewPlayer.Source is not null)
        {
            PreviewPlayer.Position = TimeSpan.FromSeconds(clamped);
        }
    }

    private void SplitButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureClipLoaded() || _segments.Count == 0)
        {
            return;
        }

        var splitTime = PlayheadSlider.Value;
        for (var i = 0; i < _segments.Count; i++)
        {
            var current = _segments[i];
            if (splitTime <= current.SourceStartSeconds + SegmentEdgeEpsilonSeconds ||
                splitTime >= current.SourceEndSeconds - SegmentEdgeEpsilonSeconds)
            {
                continue;
            }

            var left = new ClipSegment(current.SourceStartSeconds, splitTime);
            var right = new ClipSegment(splitTime, current.SourceEndSeconds);
            _segments[i] = left;
            _segments.Insert(i + 1, right);
            ReindexSegments();
            RefreshTimelineLabels();
            SegmentListView.SelectedIndex = i + 1;
            SetStatus($"Split segment at {TimeFormatter.FormatTime(splitTime)}.");
            return;
        }

        SetStatus("Playhead is not inside a segment body. Move away from segment edges and try again.");
    }

    private void DeleteSegmentButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (SegmentListView.SelectedIndex < 0 || SegmentListView.SelectedIndex >= _segments.Count)
        {
            SetStatus("Select a segment to delete.");
            return;
        }

        var removedIndex = SegmentListView.SelectedIndex;
        _segments.RemoveAt(removedIndex);
        ReindexSegments();
        RefreshTimelineLabels();

        if (_segments.Count > 0)
        {
            SegmentListView.SelectedIndex = Math.Min(removedIndex, _segments.Count - 1);
        }

        SetStatus("Segment removed.");
    }

    private void MoveLeftButton_OnClick(object sender, RoutedEventArgs e)
    {
        MoveSegmentBy(-1);
    }

    private void MoveRightButton_OnClick(object sender, RoutedEventArgs e)
    {
        MoveSegmentBy(1);
    }

    private void SegmentListView_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshControlState();
    }

    private void EffectModeCombo_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EffectModeCombo.SelectedItem is EffectMode mode)
        {
            SetStatus($"Effect mode selected: {mode}.");
        }
    }

    private void AddKeyframeButton_OnClick(object sender, RoutedEventArgs e)
    {
        var outputTime = TryMapSourcePlayheadToOutputTime(PlayheadSlider.Value, out var mappedTime)
            ? mappedTime
            : 0;

        var newKeyframe = new OrientationKeyframe
        {
            TimeSeconds = Math.Round(outputTime, 3)
        };

        if (KeyframeGrid.SelectedItem is OrientationKeyframe selected)
        {
            newKeyframe.YawDegrees = selected.YawDegrees;
            newKeyframe.PitchDegrees = selected.PitchDegrees;
            newKeyframe.RollDegrees = selected.RollDegrees;
        }

        _keyframes.Add(newKeyframe);
        SortAndReindexKeyframes();
        KeyframeGrid.SelectedItem = newKeyframe;
        SetStatus("Keyframe added.");
    }

    private void RemoveKeyframeButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (KeyframeGrid.SelectedItem is not OrientationKeyframe selected)
        {
            SetStatus("Select a keyframe to remove.");
            return;
        }

        _keyframes.Remove(selected);
        if (_keyframes.Count == 0)
        {
            _keyframes.Add(new OrientationKeyframe { TimeSeconds = 0 });
        }

        SortAndReindexKeyframes();
        SetStatus("Keyframe removed.");
    }

    private void KeyframeGrid_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshControlState();
    }

    private void KeyframeGrid_OnCellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
    {
        Dispatcher.BeginInvoke(SortAndReindexKeyframes, DispatcherPriority.Background);
    }

    private async void ExportButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (!EnsureClipLoaded())
        {
            return;
        }

        if (_segments.Count == 0)
        {
            SetStatus("No timeline segments exist. Add at least one segment before exporting.");
            return;
        }

        var saveDialog = new SaveFileDialog
        {
            Title = "Export Edited Clip",
            Filter = "MP4 Video|*.mp4",
            FileName = $"{Path.GetFileNameWithoutExtension(_sourceFilePath)}_edited.mp4"
        };
        if (saveDialog.ShowDialog() != true)
        {
            return;
        }

        await ExportAsync(saveDialog.FileName);
    }

    private async Task ExportAsync(string outputPath)
    {
        try
        {
            SetBusy(true, "Exporting with ffmpeg...");
            SortAndReindexKeyframes();

            var includeAudio = await ProbeHasAudioAsync(_sourceFilePath!);
            var effectMode = EffectModeCombo.SelectedItem is EffectMode mode ? mode : EffectMode.Regular360;
            var plan = FfmpegCommandBuilder.Build(
                _segments.ToList(),
                _keyframes.ToList(),
                effectMode,
                includeAudio);

            var psi = new ProcessStartInfo("ffmpeg")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(_sourceFilePath!);
            psi.ArgumentList.Add("-filter_complex");
            psi.ArgumentList.Add(plan.FilterGraph);
            psi.ArgumentList.Add("-map");
            psi.ArgumentList.Add(plan.VideoMapLabel);

            if (plan.AudioMapLabel is not null)
            {
                psi.ArgumentList.Add("-map");
                psi.ArgumentList.Add(plan.AudioMapLabel);
            }

            psi.ArgumentList.Add("-map_metadata");
            psi.ArgumentList.Add("0");
            psi.ArgumentList.Add("-c:v");
            psi.ArgumentList.Add("libx264");
            psi.ArgumentList.Add("-preset");
            psi.ArgumentList.Add("medium");
            psi.ArgumentList.Add("-crf");
            psi.ArgumentList.Add("18");
            psi.ArgumentList.Add("-pix_fmt");
            psi.ArgumentList.Add("yuv420p");

            if (plan.AudioMapLabel is not null)
            {
                psi.ArgumentList.Add("-c:a");
                psi.ArgumentList.Add("aac");
                psi.ArgumentList.Add("-b:a");
                psi.ArgumentList.Add("192k");
            }
            else
            {
                psi.ArgumentList.Add("-an");
            }

            psi.ArgumentList.Add("-movflags");
            psi.ArgumentList.Add("+faststart");
            psi.ArgumentList.Add(outputPath);

            using var process = new Process { StartInfo = psi };
            try
            {
                process.Start();
            }
            catch (Win32Exception)
            {
                throw new InvalidOperationException(
                    "Unable to start ffmpeg. Install ffmpeg and ensure ffmpeg.exe is on PATH.");
            }

            var stdOutTask = process.StandardOutput.ReadToEndAsync();
            var stdErrTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            var stdOut = await stdOutTask;
            var stdErr = await stdErrTask;

            if (process.ExitCode == 0)
            {
                SetStatus("Export complete.");
                ExportLogText.Text = $"Saved: {outputPath}";
            }
            else
            {
                SetStatus("Export failed. See log below.");
                ExportLogText.Text = BuildFailureLog(stdErr, stdOut);
            }
        }
        catch (Exception ex)
        {
            SetStatus("Export failed.");
            ExportLogText.Text = ex.Message;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void UpdatePlayheadUi(double seconds, bool seekPlayer)
    {
        var clamped = Math.Clamp(seconds, 0, Math.Max(_sourceDurationSeconds, 0));
        _isProgrammaticPlayheadUpdate = true;
        PlayheadSlider.Value = clamped;
        _isProgrammaticPlayheadUpdate = false;

        PlayheadText.Text = $"Playhead: {TimeFormatter.FormatTime(clamped)}";

        if (seekPlayer && PreviewPlayer.Source is not null)
        {
            PreviewPlayer.Position = TimeSpan.FromSeconds(clamped);
        }
    }

    private void ResetSegments()
    {
        _segments.Clear();
        _segments.Add(new ClipSegment(0, _sourceDurationSeconds));
        ReindexSegments();
        RefreshTimelineLabels();
    }

    private void ReindexSegments()
    {
        for (var i = 0; i < _segments.Count; i++)
        {
            _segments[i].SegmentNumber = i + 1;
        }

        RefreshControlState();
    }

    private void ResetKeyframes()
    {
        _keyframes.Clear();
        _keyframes.Add(new OrientationKeyframe { TimeSeconds = 0, KeyframeNumber = 1 });
        RefreshControlState();
    }

    private void SortAndReindexKeyframes()
    {
        var ordered = _keyframes.OrderBy(keyframe => keyframe.TimeSeconds).ToList();
        _keyframes.Clear();
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].KeyframeNumber = i + 1;
            _keyframes.Add(ordered[i]);
        }

        RefreshControlState();
    }

    private void RefreshTimelineLabels()
    {
        var editedDuration = _segments.Sum(segment => segment.DurationSeconds);
        OutputDurationText.Text = $"Edited Duration: {TimeFormatter.FormatTime(editedDuration)}";
        SourceDurationText.Text = $"Source Duration: {TimeFormatter.FormatTime(_sourceDurationSeconds)}";
        RefreshControlState();
    }

    private void SetBusy(bool busy, string? message = null)
    {
        _isBusy = busy;
        if (!string.IsNullOrWhiteSpace(message))
        {
            StatusText.Text = message;
        }

        RefreshControlState();
    }

    private void SetStatus(string status)
    {
        StatusText.Text = status;
    }

    private void MoveSegmentBy(int direction)
    {
        var fromIndex = SegmentListView.SelectedIndex;
        if (fromIndex < 0 || fromIndex >= _segments.Count)
        {
            SetStatus("Select a segment first.");
            return;
        }

        var toIndex = fromIndex + direction;
        if (toIndex < 0 || toIndex >= _segments.Count)
        {
            return;
        }

        var segment = _segments[fromIndex];
        _segments.RemoveAt(fromIndex);
        _segments.Insert(toIndex, segment);
        ReindexSegments();
        SegmentListView.SelectedIndex = toIndex;
        SetStatus("Segment moved.");
    }

    private bool EnsureClipLoaded()
    {
        if (!string.IsNullOrWhiteSpace(_sourceFilePath))
        {
            return true;
        }

        SetStatus("Import a clip first.");
        return false;
    }

    private bool TryMapSourcePlayheadToOutputTime(double sourcePlayheadSeconds, out double outputTimelineSeconds)
    {
        var accumulated = 0.0;
        foreach (var segment in _segments)
        {
            if (sourcePlayheadSeconds >= segment.SourceStartSeconds &&
                sourcePlayheadSeconds <= segment.SourceEndSeconds)
            {
                outputTimelineSeconds = accumulated + (sourcePlayheadSeconds - segment.SourceStartSeconds);
                return true;
            }

            accumulated += segment.DurationSeconds;
        }

        outputTimelineSeconds = 0;
        return false;
    }

    private void RefreshControlState()
    {
        var hasClip = !string.IsNullOrWhiteSpace(_sourceFilePath);
        var hasSegments = _segments.Count > 0;
        var selectedSegment = SegmentListView.SelectedIndex;
        var hasSelectedSegment = selectedSegment >= 0 && selectedSegment < _segments.Count;
        var hasSelectedKeyframe = KeyframeGrid.SelectedItem is OrientationKeyframe;

        ImportButton.IsEnabled = !_isBusy;
        PlayButton.IsEnabled = !_isBusy && hasClip;
        PauseButton.IsEnabled = !_isBusy && hasClip;
        StopButton.IsEnabled = !_isBusy && hasClip;
        SplitButton.IsEnabled = !_isBusy && hasClip && hasSegments;
        DeleteSegmentButton.IsEnabled = !_isBusy && hasSelectedSegment;
        MoveLeftButton.IsEnabled = !_isBusy && hasSelectedSegment && selectedSegment > 0;
        MoveRightButton.IsEnabled = !_isBusy && hasSelectedSegment && selectedSegment < _segments.Count - 1;
        AddKeyframeButton.IsEnabled = !_isBusy && hasClip;
        RemoveKeyframeButton.IsEnabled = !_isBusy && hasSelectedKeyframe;
        ExportButton.IsEnabled = !_isBusy && hasClip && hasSegments;
        PlayheadSlider.IsEnabled = !_isBusy && hasClip;
        KeyframeGrid.IsEnabled = !_isBusy && hasClip;
        SegmentListView.IsEnabled = !_isBusy && hasClip;
        EffectModeCombo.IsEnabled = !_isBusy && hasClip;
    }

    private static async Task<double?> ProbeDurationSecondsAsync(string sourcePath)
    {
        var result = await RunProcessAsync(
            "ffprobe",
            [
                "-v",
                "error",
                "-show_entries",
                "format=duration",
                "-of",
                "default=nokey=1:noprint_wrappers=1",
                sourcePath
            ]);

        if (result.ExitCode != 0)
        {
            return null;
        }

        var parsed = double.TryParse(
            result.StdOut.Trim(),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var duration);
        return parsed ? duration : null;
    }

    private static async Task<bool> ProbeHasAudioAsync(string sourcePath)
    {
        var result = await RunProcessAsync(
            "ffprobe",
            [
                "-v",
                "error",
                "-select_streams",
                "a:0",
                "-show_entries",
                "stream=index",
                "-of",
                "csv=p=0",
                sourcePath
            ]);

        return result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.StdOut);
    }

    private static async Task<ProcessResult> RunProcessAsync(string executable, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(executable)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Win32Exception)
        {
            return new ProcessResult(-1, string.Empty, $"{executable} not found on PATH.");
        }

        var stdOutTask = process.StandardOutput.ReadToEndAsync();
        var stdErrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        return new ProcessResult(process.ExitCode, await stdOutTask, await stdErrTask);
    }

    private static string BuildFailureLog(string stdErr, string stdOut)
    {
        var combined = string.IsNullOrWhiteSpace(stdErr) ? stdOut : stdErr;
        if (string.IsNullOrWhiteSpace(combined))
        {
            return "ffmpeg returned a non-zero exit code without diagnostic output.";
        }

        var lines = combined
            .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .TakeLast(12);
        return string.Join(Environment.NewLine, lines);
    }

    private readonly record struct ProcessResult(int ExitCode, string StdOut, string StdErr);

    private void ApplySourceHintsFromOpenedMedia()
    {
        var width = PreviewPlayer.NaturalVideoWidth;
        var height = PreviewPlayer.NaturalVideoHeight;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var ratio = width / (double)height;
        if (Math.Abs(ratio - 2.0) > 0.05)
        {
            return;
        }

        EffectModeCombo.SelectedItem = EffectMode.Regular360;
        ExportLogText.Text = $"Detected 2:1 equirectangular source ({width}x{height}).";
    }

    private static async Task<string?> CreatePreviewProxyAsync(string sourcePath)
    {
        var fileInfo = new FileInfo(sourcePath);
        var cacheKey = BuildPreviewCacheKey(fileInfo);
        var cacheDirectory = Path.Combine(Path.GetTempPath(), "Cam360Editor", "preview-cache");
        Directory.CreateDirectory(cacheDirectory);

        var previewPath = Path.Combine(cacheDirectory, $"{cacheKey}.mp4");
        if (File.Exists(previewPath))
        {
            return previewPath;
        }

        var result = await RunProcessAsync(
            "ffmpeg",
            [
                "-y",
                "-i",
                sourcePath,
                "-map",
                "0:v:0",
                "-map",
                "0:a?",
                "-vf",
                "scale='if(gt(iw,1920),1920,iw)':-2:flags=lanczos",
                "-c:v",
                "libx264",
                "-preset",
                "veryfast",
                "-crf",
                "20",
                "-pix_fmt",
                "yuv420p",
                "-c:a",
                "aac",
                "-b:a",
                "128k",
                "-movflags",
                "+faststart",
                previewPath
            ]);

        if (result.ExitCode != 0 || !File.Exists(previewPath))
        {
            TryDeleteFile(previewPath);
            return null;
        }

        return previewPath;
    }

    private static string BuildPreviewCacheKey(FileInfo fileInfo)
    {
        var fingerprint = $"{fileInfo.FullName}|{fileInfo.Length}|{fileInfo.LastWriteTimeUtc.Ticks}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint));
        return Convert.ToHexString(hash[..10]).ToLowerInvariant();
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }
}
