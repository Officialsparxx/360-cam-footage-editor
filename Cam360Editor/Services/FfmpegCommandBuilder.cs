using System.Globalization;
using Cam360Editor.Models;

namespace Cam360Editor.Services;

internal enum EffectMode
{
    Regular360,
    SmallWorld,
    BigWorld
}

internal sealed class FfmpegExportPlan
{
    public required string FilterGraph { get; init; }

    public required string VideoMapLabel { get; init; }

    public string? AudioMapLabel { get; init; }
}

internal static class FfmpegCommandBuilder
{
    public static FfmpegExportPlan Build(
        IReadOnlyList<ClipSegment> segments,
        IReadOnlyList<OrientationKeyframe> keyframes,
        EffectMode effectMode,
        bool includeAudio)
    {
        if (segments.Count == 0)
        {
            throw new InvalidOperationException("Cannot build export plan with zero segments.");
        }

        var outputDuration = segments.Sum(segment => segment.DurationSeconds);
        var steps = new List<string>();
        var videoLabels = new List<string>(segments.Count);
        var audioLabels = new List<string>(segments.Count);

        for (var i = 0; i < segments.Count; i++)
        {
            var segment = segments[i];
            var videoLabel = $"[v{i}]";
            var audioLabel = $"[a{i}]";
            videoLabels.Add(videoLabel);
            audioLabels.Add(audioLabel);

            steps.Add(
                $"[0:v]trim=start={Fmt(segment.SourceStartSeconds)}:end={Fmt(segment.SourceEndSeconds)},setpts=PTS-STARTPTS{videoLabel}");
            if (includeAudio)
            {
                steps.Add(
                    $"[0:a]atrim=start={Fmt(segment.SourceStartSeconds)}:end={Fmt(segment.SourceEndSeconds)},asetpts=PTS-STARTPTS{audioLabel}");
            }
        }

        var baseVideo = segments.Count == 1 ? "[v0]" : "[basev]";
        if (segments.Count > 1)
        {
            steps.Add($"{string.Concat(videoLabels)}concat=n={segments.Count}:v=1:a=0[basev]");
        }

        string? baseAudio = null;
        if (includeAudio)
        {
            baseAudio = segments.Count == 1 ? "[a0]" : "[basea]";
            if (segments.Count > 1)
            {
                steps.Add($"{string.Concat(audioLabels)}concat=n={segments.Count}:v=0:a=1[basea]");
            }
        }

        var finalVideo = BuildTransformSteps(steps, baseVideo, keyframes, effectMode, outputDuration);
        return new FfmpegExportPlan
        {
            FilterGraph = string.Join(';', steps),
            VideoMapLabel = finalVideo,
            AudioMapLabel = baseAudio
        };
    }

    private static string BuildTransformSteps(
        ICollection<string> steps,
        string baseVideo,
        IReadOnlyList<OrientationKeyframe> keyframes,
        EffectMode effectMode,
        double outputDuration)
    {
        var normalizedKeyframes = NormalizeKeyframes(keyframes, outputDuration);
        var projectionNeedsTransform = effectMode != EffectMode.Regular360;
        var hasRotation = normalizedKeyframes.Any(
            keyframe =>
                Math.Abs(keyframe.YawDegrees) > 0.0001 ||
                Math.Abs(keyframe.PitchDegrees) > 0.0001 ||
                Math.Abs(keyframe.RollDegrees) > 0.0001);

        if (!projectionNeedsTransform && !hasRotation)
        {
            return baseVideo;
        }

        var intervals = BuildIntervals(normalizedKeyframes, outputDuration);
        if (intervals.Count == 1)
        {
            var interval = intervals[0];
            steps.Add($"{baseVideo}{BuildV360Filter(effectMode, interval.Keyframe)}[fxv]");
            return "[fxv]";
        }

        var splitLabels = Enumerable.Range(0, intervals.Count).Select(index => $"[vsplit{index}]").ToList();
        steps.Add($"{baseVideo}split={intervals.Count}{string.Concat(splitLabels)}");

        var transformedLabels = new List<string>(intervals.Count);
        for (var i = 0; i < intervals.Count; i++)
        {
            var interval = intervals[i];
            var transformedLabel = $"[vfx{i}]";
            transformedLabels.Add(transformedLabel);

            steps.Add(
                $"{splitLabels[i]}trim=start={Fmt(interval.StartSeconds)}:end={Fmt(interval.EndSeconds)},setpts=PTS-STARTPTS{BuildV360Filter(effectMode, interval.Keyframe)}{transformedLabel}");
        }

        steps.Add($"{string.Concat(transformedLabels)}concat=n={intervals.Count}:v=1:a=0[fxv]");
        return "[fxv]";
    }

    private static List<KeyframeInterval> BuildIntervals(
        IReadOnlyList<OrientationKeyframe> normalizedKeyframes,
        double outputDuration)
    {
        var intervals = new List<KeyframeInterval>();
        for (var i = 0; i < normalizedKeyframes.Count; i++)
        {
            var start = normalizedKeyframes[i].TimeSeconds;
            var end = i + 1 < normalizedKeyframes.Count ? normalizedKeyframes[i + 1].TimeSeconds : outputDuration;
            if (end - start <= 0.001)
            {
                continue;
            }

            intervals.Add(new KeyframeInterval(start, end, normalizedKeyframes[i]));
        }

        if (intervals.Count == 0)
        {
            intervals.Add(new KeyframeInterval(0, outputDuration, normalizedKeyframes[0]));
        }

        return intervals;
    }

    private static List<OrientationKeyframe> NormalizeKeyframes(IReadOnlyList<OrientationKeyframe> keyframes, double outputDuration)
    {
        var ordered = keyframes
            .Where(keyframe => !double.IsNaN(keyframe.TimeSeconds) && !double.IsInfinity(keyframe.TimeSeconds))
            .Select(
                keyframe => new OrientationKeyframe
                {
                    TimeSeconds = Math.Clamp(Math.Round(keyframe.TimeSeconds, 3), 0, outputDuration),
                    YawDegrees = keyframe.YawDegrees,
                    PitchDegrees = keyframe.PitchDegrees,
                    RollDegrees = keyframe.RollDegrees
                })
            .OrderBy(keyframe => keyframe.TimeSeconds)
            .ToList();

        if (ordered.Count == 0)
        {
            ordered.Add(new OrientationKeyframe());
        }

        if (ordered[0].TimeSeconds > 0)
        {
            ordered.Insert(0, new OrientationKeyframe { TimeSeconds = 0 });
        }

        var deduped = new List<OrientationKeyframe>(ordered.Count);
        foreach (var keyframe in ordered)
        {
            if (deduped.Count > 0 && Math.Abs(deduped[^1].TimeSeconds - keyframe.TimeSeconds) < 0.001)
            {
                deduped[^1] = keyframe;
                continue;
            }

            deduped.Add(keyframe);
        }

        return deduped;
    }

    private static string BuildV360Filter(EffectMode mode, OrientationKeyframe keyframe)
    {
        var yaw = keyframe.YawDegrees;
        var pitch = keyframe.PitchDegrees;
        var roll = keyframe.RollDegrees;

        return mode switch
        {
            EffectMode.Regular360 =>
                $",v360=input=equirect:output=equirect:yaw={Fmt(yaw)}:pitch={Fmt(pitch)}:roll={Fmt(roll)}",
            EffectMode.SmallWorld =>
                $",v360=input=equirect:output=flat:d_fov=150:yaw={Fmt(yaw)}:pitch={Fmt(90 + pitch)}:roll={Fmt(roll)}",
            EffectMode.BigWorld =>
                $",v360=input=equirect:output=flat:d_fov=150:yaw={Fmt(yaw)}:pitch={Fmt(-90 + pitch)}:roll={Fmt(roll)}",
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported effect mode.")
        };
    }

    private static string Fmt(double value)
    {
        return value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private readonly record struct KeyframeInterval(
        double StartSeconds,
        double EndSeconds,
        OrientationKeyframe Keyframe);
}
