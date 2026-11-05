using System.Globalization;
using System.Text;
using Adenvo.Frame.Core.Commands;
using Adenvo.Frame.Core.Effects;
using Adenvo.Frame.Core.Model;
using Adenvo.Frame.Core.Time;

namespace Adenvo.Frame.Core.Scripting;

/// <summary>Outcome of running a script: messages per statement, or the first error with its line.</summary>
public sealed record ScriptResult(bool Success, IReadOnlyList<string> Log, int? ErrorLine = null, string? Error = null, IReadOnlyList<string>? CreatedClipIds = null);

public sealed class ScriptException(int line, string message) : Exception(message)
{
    public int Line { get; } = line;
}

/// <summary>
/// "Adenvo Script": a small editing language that turns readable lines into the same typed edit commands the UI,
/// AI and MCP use. It cannot run arbitrary code, read or write files, or reach the network, so scripts are safe to
/// share. A run is atomic: the whole script becomes one undo step, and if any line fails nothing is changed.
/// See <see cref="Reference"/> for the statements.
/// </summary>
public static class AdenvoScript
{
    public const int MaxLines = 5000;

    public const string Reference =
        """
        # Adenvo Script — one command per line, '#' starts a comment.
        # Times: 2s, 1.5s, 45f (frames) or 00:00:02:10 (timecode). Clip references:
        #   @last = the clip the previous line made or changed, @1 @2 … = clips this script placed,
        #   "Name" = the first clip of that media (or title text) on the timeline.
        place "clip.mp4" at 0s                      # media must be in the project (import it first)
        place "clip.mp4" at 5s length 3s from 10s track V2
        title "Hello world" at 0s length 3s
        effect gaussian_blur radius=8 on @last      # any effect id, optional parameters
        set scale=120 opacity=80 on @last           # transform: positionX positionY scale rotation opacity anchorX anchorY
        set gaussian_blur.radius=20 on @last        # parameter of the clip's first effect of that type
        key scale 0s=100 2s=130 ease EaseInOut on @last   # keyframes at clip-relative times
        animate fade_in on @last                    # fade_in fade_out fade_in_out zoom_in zoom_out pop_in slide_in_left …
        transition cross_dissolve 1s at end of @1   # at start|end of a clip
        gain -6 on @last                            # audio clip gain in dB
        move @2 to 8s
        split @1 at 2s                              # sequence time
        cut at 4s                                   # split every unlocked track at 4 s
        delete @2                                   # 'ripple delete @2' closes the gap
        track add video                             # or: track add audio
        """;

    /// <summary>Runs <paramref name="script"/> against <paramref name="engine"/>. With <paramref name="dryRun"/> the project is not changed.</summary>
    public static ScriptResult Run(EditEngine engine, string script, bool dryRun)
    {
        var target = dryRun ? new EditEngine(engine.Project) : engine;
        var mergeKey = $"script-{Guid.NewGuid():N}";
        var state = new State(target, mergeKey);
        var lines = (script ?? "").Replace("\r\n", "\n").Split('\n');
        if (lines.Length > MaxLines) return new ScriptResult(false, [], 1, $"A script can have at most {MaxLines} lines.");
        try
        {
            for (var i = 0; i < lines.Length; i++)
            {
                state.Line = i + 1;
                var tokens = Tokenize(lines[i], i + 1);
                if (tokens.Count == 0) continue;
                Statement(state, tokens);
            }
        }
        catch (ScriptException ex)
        {
            if (!dryRun && state.Steps > 0) engine.Undo("script"); // the merged steps undo together
            return new ScriptResult(false, state.Log, ex.Line, ex.Message);
        }
        if (state.Steps == 0) state.Log.Add("Nothing to do.");
        else state.Log.Add(dryRun ? $"Dry run OK: {state.Steps} edit(s) would be applied as one undo step." : $"Applied {state.Steps} edit(s) as one undo step.");
        return new ScriptResult(true, state.Log, CreatedClipIds: state.Placed);
    }

    private sealed class State(EditEngine engine, string mergeKey)
    {
        public EditEngine Engine { get; } = engine;
        public int Line { get; set; }
        public int Steps { get; set; }
        public List<string> Log { get; } = [];
        public List<string> Placed { get; } = [];
        public string? Last { get; set; }
        public Project Project => Engine.Project;
        public Sequence Seq => Engine.Project.ActiveSequence;

        public EditResult Exec(string label, params EditCommand[] commands)
        {
            var r = Engine.Execute(new EditRequest { Label = "Run script", Commands = commands, MergeKey = mergeKey, Source = "script" });
            if (!r.Success) throw new ScriptException(Line, $"{label}: {r.ErrorSummary}");
            Steps++;
            return r;
        }

        public ScriptException Error(string message) => new(Line, message);
    }

    // ---- statements ------------------------------------------------------------------------------

    private static void Statement(State s, List<string> t)
    {
        switch (t[0].ToLowerInvariant())
        {
            case "place": Place(s, t); break;
            case "title": Title(s, t); break;
            case "effect": EffectStmt(s, t); break;
            case "set": Set(s, t); break;
            case "key": Key(s, t); break;
            case "animate": Animate(s, t); break;
            case "transition": TransitionStmt(s, t); break;
            case "gain": Gain(s, t); break;
            case "move": Move(s, t); break;
            case "split": Split(s, t); break;
            case "cut": Cut(s, t); break;
            case "delete": Delete(s, t, 1, ripple: false); break;
            case "ripple" when t.Count > 1 && t[1].Equals("delete", StringComparison.OrdinalIgnoreCase): Delete(s, t, 2, ripple: true); break;
            case "track": TrackStmt(s, t); break;
            default: throw s.Error($"Unknown command '{t[0]}'. Known: place, title, effect, set, key, animate, transition, gain, move, split, cut, delete, ripple delete, track.");
        }
    }

    private static void Place(State s, List<string> t)
    {
        var name = Arg(s, t, 1, "media name");
        var media = s.Project.Media.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? s.Project.Media.FirstOrDefault(m => Path.GetFileNameWithoutExtension(m.Name).Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw s.Error($"No media named \"{name}\" in the project. Import it first (Ctrl+I). Media: {string.Join(", ", s.Project.Media.Select(m => m.Name).Take(10))}.");
        var opts = Options(s, t, 2, "at", "length", "from", "track");
        var fps = s.Seq.FrameRate;
        var start = Time(s, Need(s, opts, "at"), fps);
        var from = opts.TryGetValue("from", out var f) ? Time(s, f, fps) : 0;
        var length = opts.TryGetValue("length", out var l) ? Time(s, l, fps)
            : media.IsStill ? (Rational.FromInt(5) * fps).Round() : MediaRules.MaxSourceFrames(media, fps) - from;
        if (length < 1) throw s.Error("Length must be at least one frame.");
        string? video = null, audio = null;
        var named = opts.GetValueOrDefault("track")?.ToUpperInvariant();
        if (media.HasVideo) video = FreeTrack(s, TrackKind.Video, named is not null && named.StartsWith('V') ? named : null, start, length);
        if (media.HasAudio) audio = FreeTrack(s, TrackKind.Audio, named is not null && named.StartsWith('A') ? named : null, start, length);
        if (named is not null && !named.StartsWith('V') && !named.StartsWith('A')) throw s.Error("Track must look like V2 or A1.");
        var r = s.Exec($"place \"{name}\"", new PlaceMedia(s.Seq.Id, media.Id, start, video, audio, from, length));
        var clip = r.CreatedIds.FirstOrDefault(id => s.Seq.FindClip(id) is { } h && h.Track.Kind == TrackKind.Video) ?? r.CreatedIds.First(id => s.Seq.FindClip(id) is not null);
        s.Placed.Add(clip);
        s.Last = clip;
        s.Log.Add($"Line {s.Line}: placed {media.Name} at frame {start} ({length} frames) as @{s.Placed.Count}.");
    }

    private static void Title(State s, List<string> t)
    {
        var text = Arg(s, t, 1, "title text");
        var opts = Options(s, t, 2, "at", "length", "track", "size");
        var fps = s.Seq.FrameRate;
        var start = Time(s, Need(s, opts, "at"), fps);
        var length = opts.TryGetValue("length", out var l) ? Time(s, l, fps) : (Rational.FromInt(5) * fps).Round();
        var content = TitleContent.Default with { Text = text };
        if (opts.TryGetValue("size", out var size)) content = content with { FontSize = Number(s, size) };
        // Titles go above existing picture unless a track is named.
        string track;
        if (opts.TryGetValue("track", out var named)) track = FreeTrack(s, TrackKind.Video, named, start, length);
        else
        {
            var videos = s.Seq.Tracks.Where(x => x.Kind == TrackKind.Video).ToList();
            var highest = videos.FindLastIndex(x => x.Clips.Any(c => c.Start < start + length && start < c.End));
            var free = videos.Skip(highest + 1).FirstOrDefault(x => !x.Locked && x.Clips.All(c => c.End <= start || c.Start >= start + length));
            if (free is null) { s.Exec("add track", new AddTrack(s.Seq.Id, TrackKind.Video)); free = s.Seq.Tracks.Last(x => x.Kind == TrackKind.Video); }
            track = free.Id;
        }
        var r = s.Exec("title", new AddTitle(s.Seq.Id, track, start, length, content));
        s.Placed.Add(r.CreatedIds[0]);
        s.Last = r.CreatedIds[0];
        s.Log.Add($"Line {s.Line}: title \"{Shorten(text)}\" at frame {start} as @{s.Placed.Count}.");
    }

    private static void EffectStmt(State s, List<string> t)
    {
        var type = Arg(s, t, 1, "effect id");
        var def = EffectCatalog.Find(type) ?? EffectCatalog.All.FirstOrDefault(d => d.Label.Equals(type, StringComparison.OrdinalIgnoreCase))
            ?? throw s.Error($"Unknown effect '{type}'. Effects: {string.Join(", ", EffectCatalog.All.Select(d => d.Type))}.");
        var (assignments, clip) = AssignmentsOn(s, t, 2);
        var r = s.Exec($"effect {def.Type}", new AddEffect(clip, def.Type));
        var fxId = r.CreatedIds.Single();
        var cmds = assignments.Select(a =>
        {
            if (def.Param(a.Name) is null) throw s.Error($"{def.Label} has no parameter '{a.Name}'. Parameters: {string.Join(", ", def.Params.Select(p => p.Name))}.");
            return (EditCommand)new SetParam(clip, $"effect.{fxId}.{a.Name}", Number(s, a.Value));
        }).ToArray();
        if (cmds.Length > 0) s.Exec($"effect {def.Type}", cmds);
        s.Last = clip;
        s.Log.Add($"Line {s.Line}: added {def.Label}.");
    }

    private static void Set(State s, List<string> t)
    {
        var (assignments, clip) = AssignmentsOn(s, t, 1);
        if (assignments.Count == 0) throw s.Error("Give at least one name=value.");
        s.Exec("set", [.. assignments.Select(a => (EditCommand)new SetParam(clip, PropertyPath(s, clip, a.Name), Number(s, a.Value)))]);
        s.Last = clip;
        s.Log.Add($"Line {s.Line}: set {string.Join(", ", assignments.Select(a => $"{a.Name}={a.Value}"))}.");
    }

    private static void Key(State s, List<string> t)
    {
        var prop = Arg(s, t, 1, "property");
        var on = t.FindIndex(x => x.Equals("on", StringComparison.OrdinalIgnoreCase));
        if (on < 0) throw s.Error("Say which clip: '… on @last'.");
        var clip = Ref(s, t, on + 1);
        var path = PropertyPath(s, clip, prop);
        var easing = Easing.Linear;
        var keys = new List<EditCommand>();
        var length = s.Seq.FindClip(clip)!.Value.Clip.Length;
        for (var i = 2; i < on; i++)
        {
            if (t[i].Equals("ease", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= on || !Enum.TryParse(t[i + 1], true, out easing)) throw s.Error($"Easing must be one of {string.Join(", ", Enum.GetNames<Easing>())}.");
                i++;
                continue;
            }
            var eq = t[i].IndexOf('=');
            if (eq <= 0) throw s.Error($"Write keyframes as time=value, e.g. 1s=120 (got '{t[i]}').");
            var frame = Time(s, t[i][..eq], s.Seq.FrameRate);
            if (frame >= length) throw s.Error($"{t[i][..eq]} is past the end of the clip ({length} frames).");
            keys.Add(new SetKeyframe(clip, path, frame, Number(s, t[i][(eq + 1)..]), Easing.Linear));
        }
        if (keys.Count == 0) throw s.Error("Give at least one keyframe, e.g. 0s=100 2s=120.");
        keys = keys.Select(k => (EditCommand)((SetKeyframe)k with { Easing = easing })).ToList();
        s.Exec($"key {prop}", [.. keys]);
        s.Last = clip;
        s.Log.Add($"Line {s.Line}: {keys.Count} keyframe(s) on {prop}.");
    }

    private static void Animate(State s, List<string> t)
    {
        var id = Arg(s, t, 1, "animation");
        var preset = AnimationPresets.Find(id) ?? throw s.Error($"Unknown animation '{id}'. Animations: {string.Join(", ", AnimationPresets.All.Select(p => p.Id))}.");
        var clip = OnRef(s, t, 2);
        var c = s.Seq.FindClip(clip)!.Value.Clip;
        IReadOnlyList<EditCommand> cmds;
        try { cmds = AnimationPresets.Build(c, preset.Id, s.Seq.Width, s.Seq.Height, s.Seq.FrameRate); }
        catch (ArgumentException ex) { throw s.Error(ex.Message); }
        s.Exec($"animate {id}", [.. cmds]);
        s.Last = clip;
        s.Log.Add($"Line {s.Line}: animated with {preset.Label}.");
    }

    private static void TransitionStmt(State s, List<string> t)
    {
        var type = Arg(s, t, 1, "transition id");
        if (TransitionCatalog.Find(type) is null) throw s.Error($"Unknown transition '{type}'. Transitions: {string.Join(", ", TransitionCatalog.All.Select(d => d.Type))}.");
        var i = 2;
        var duration = Math.Max(1, s.Seq.FrameRate.Round());
        if (i < t.Count && !t[i].Equals("at", StringComparison.OrdinalIgnoreCase)) duration = Time(s, t[i++], s.Seq.FrameRate);
        // at start|end of REF
        if (i + 3 >= t.Count || !t[i].Equals("at", StringComparison.OrdinalIgnoreCase) || !t[i + 2].Equals("of", StringComparison.OrdinalIgnoreCase))
            throw s.Error("Write: transition cross_dissolve 1s at end of @1");
        var edge = t[i + 1].ToLowerInvariant() switch { "start" => ClipEdge.Start, "end" => ClipEdge.End, _ => throw s.Error("Use 'at start of' or 'at end of'.") };
        var clip = Ref(s, t, i + 3);
        s.Exec($"transition {type}", new AddTransition(clip, edge, type, duration));
        s.Last = clip;
        s.Log.Add($"Line {s.Line}: {type} ({duration} frames) at the {edge.ToString().ToLowerInvariant()} of the clip.");
    }

    private static void Gain(State s, List<string> t)
    {
        var db = Number(s, Arg(s, t, 1, "gain in dB").Replace("dB", "", StringComparison.OrdinalIgnoreCase));
        var clip = OnRef(s, t, 2);
        // A video clip's gain goes to its linked audio.
        var hit = s.Seq.FindClip(clip)!.Value;
        var audio = hit.Track.Kind == TrackKind.Audio ? hit.Clip.Id
            : s.Seq.Tracks.Where(x => x.Kind == TrackKind.Audio).SelectMany(x => x.Clips).FirstOrDefault(c => c.LinkId is not null && c.LinkId == hit.Clip.LinkId)?.Id
            ?? throw s.Error("That clip has no audio.");
        s.Exec("gain", new SetClipProperties(audio, db));
        s.Last = clip;
        s.Log.Add($"Line {s.Line}: gain {db:0.#} dB.");
    }

    private static void Move(State s, List<string> t)
    {
        var clip = Ref(s, t, 1);
        if (t.Count < 4 || !t[2].Equals("to", StringComparison.OrdinalIgnoreCase)) throw s.Error("Write: move @1 to 8s");
        var to = Time(s, t[3], s.Seq.FrameRate);
        var start = s.Seq.FindClip(clip)!.Value.Clip.Start;
        s.Exec("move", new MoveClips([clip], to - start));
        s.Last = clip;
        s.Log.Add($"Line {s.Line}: moved to frame {to}.");
    }

    private static void Split(State s, List<string> t)
    {
        var clip = Ref(s, t, 1);
        if (t.Count < 4 || !t[2].Equals("at", StringComparison.OrdinalIgnoreCase)) throw s.Error("Write: split @1 at 2s");
        var at = Time(s, t[3], s.Seq.FrameRate);
        s.Exec("split", new SplitClip(clip, at));
        s.Last = clip;
        s.Log.Add($"Line {s.Line}: split at frame {at}.");
    }

    private static void Cut(State s, List<string> t)
    {
        if (t.Count < 3 || !t[1].Equals("at", StringComparison.OrdinalIgnoreCase)) throw s.Error("Write: cut at 4s");
        var at = Time(s, t[2], s.Seq.FrameRate);
        var seen = new HashSet<string>();
        var targets = s.Seq.Tracks.Where(x => !x.Locked).SelectMany(x => x.Clips)
            .Where(c => at > c.Start && at < c.End && (c.LinkId is null || seen.Add(c.LinkId))).Select(c => (EditCommand)new SplitClip(c.Id, at)).ToArray();
        if (targets.Length == 0) throw s.Error($"No clip crosses frame {at}.");
        s.Exec("cut", targets);
        s.Log.Add($"Line {s.Line}: cut {targets.Length} clip(s) at frame {at}.");
    }

    private static void Delete(State s, List<string> t, int refIndex, bool ripple)
    {
        var clip = Ref(s, t, refIndex);
        s.Exec("delete", new DeleteClip(clip, ripple));
        if (s.Last == clip) s.Last = null;
        s.Log.Add($"Line {s.Line}: {(ripple ? "ripple " : "")}deleted a clip.");
    }

    private static void TrackStmt(State s, List<string> t)
    {
        if (t.Count < 3 || !t[1].Equals("add", StringComparison.OrdinalIgnoreCase)) throw s.Error("Write: track add video (or audio)");
        var kind = t[2].ToLowerInvariant() switch { "video" => TrackKind.Video, "audio" => TrackKind.Audio, _ => throw s.Error("Track kind must be video or audio.") };
        s.Exec("track add", new AddTrack(s.Seq.Id, kind));
        s.Log.Add($"Line {s.Line}: added a {t[2].ToLowerInvariant()} track.");
    }

    // ---- helpers ---------------------------------------------------------------------------------

    private static string FreeTrack(State s, TrackKind kind, string? named, long start, long length)
    {
        var tracks = s.Seq.Tracks.Where(x => x.Kind == kind).ToList();
        bool Free(Track x) => !x.Locked && x.Clips.All(c => c.End <= start || c.Start >= start + length);
        if (named is not null)
        {
            var prefix = kind == TrackKind.Video ? 'V' : 'A';
            if (named.Length < 2 || char.ToUpperInvariant(named[0]) != prefix || !int.TryParse(named[1..], out var n) || n < 1 || n > 32)
                throw s.Error($"Track must look like {prefix}1, {prefix}2 …");
            while (s.Seq.Tracks.Count(x => x.Kind == kind) < n) s.Exec("add track", new AddTrack(s.Seq.Id, kind));
            var tr = s.Seq.Tracks.Where(x => x.Kind == kind).ElementAt(n - 1);
            if (!Free(tr)) throw s.Error($"{named.ToUpperInvariant()} is not free between frames {start} and {start + length}.");
            return tr.Id;
        }
        if (tracks.FirstOrDefault(Free) is { } free) return free.Id;
        s.Exec("add track", new AddTrack(s.Seq.Id, kind));
        return s.Seq.Tracks.Last(x => x.Kind == kind).Id;
    }

    private static string PropertyPath(State s, string clip, string name)
    {
        if (EffectCatalog.TransformParams.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } tp) return $"transform.{tp.Name}";
        var dot = name.IndexOf('.');
        if (dot > 0)
        {
            var type = name[..dot];
            var param = name[(dot + 1)..];
            var fx = s.Seq.FindClip(clip)!.Value.Clip.Effects.FirstOrDefault(e => e.Type.Equals(type, StringComparison.OrdinalIgnoreCase))
                ?? throw s.Error($"The clip has no '{type}' effect; add it first with 'effect {type} on …'.");
            return $"effect.{fx.Id}.{param}";
        }
        throw s.Error($"Unknown property '{name}'. Use {string.Join(", ", EffectCatalog.TransformParams.Select(p => p.Name))} or effect.parameter (e.g. gaussian_blur.radius).");
    }

    private static (List<(string Name, string Value)>, string Clip) AssignmentsOn(State s, List<string> t, int from)
    {
        var on = t.FindIndex(x => x.Equals("on", StringComparison.OrdinalIgnoreCase));
        if (on < 0) throw s.Error("Say which clip: '… on @last'.");
        var list = new List<(string, string)>();
        for (var i = from; i < on; i++)
        {
            var eq = t[i].IndexOf('=');
            if (eq <= 0 || eq == t[i].Length - 1) throw s.Error($"Write values as name=value (got '{t[i]}').");
            list.Add((t[i][..eq], t[i][(eq + 1)..]));
        }
        return (list, Ref(s, t, on + 1));
    }

    private static string OnRef(State s, List<string> t, int i)
    {
        if (i >= t.Count || !t[i].Equals("on", StringComparison.OrdinalIgnoreCase)) throw s.Error("Say which clip: '… on @last'.");
        return Ref(s, t, i + 1);
    }

    private static string Ref(State s, List<string> t, int i)
    {
        if (i >= t.Count) throw s.Error("A clip reference is missing (@last, @1, or \"Name\").");
        var r = t[i];
        string? id;
        if (r.Equals("@last", StringComparison.OrdinalIgnoreCase)) id = s.Last ?? throw s.Error("@last: no clip yet; place one first.");
        else if (r.StartsWith('@') && int.TryParse(r[1..], out var n))
            id = n >= 1 && n <= s.Placed.Count ? s.Placed[n - 1] : throw s.Error($"@{n}: this script has placed {s.Placed.Count} clip(s) so far.");
        else
        {
            var name = r.StartsWith('@') ? r[1..] : r;
            id = s.Seq.Tracks.OrderBy(x => x.Kind).SelectMany(x => x.Clips).OrderBy(c => c.Start).FirstOrDefault(c =>
                c.IsTitle ? c.Title!.Text.Equals(name, StringComparison.OrdinalIgnoreCase)
                : s.Project.FindMedia(c.MediaId) is { } m && (m.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(m.Name).Equals(name, StringComparison.OrdinalIgnoreCase)))?.Id
                ?? throw s.Error($"No clip of \"{name}\" on the timeline.");
        }
        if (s.Seq.FindClip(id) is null) throw s.Error($"{r} refers to a clip that no longer exists.");
        return id;
    }

    private static Dictionary<string, string> Options(State s, List<string> t, int from, params string[] allowed)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = from; i < t.Count; i += 2)
        {
            var key = t[i].ToLowerInvariant();
            if (!allowed.Contains(key)) throw s.Error($"Unexpected '{t[i]}'. Expected one of: {string.Join(", ", allowed)}.");
            if (i + 1 >= t.Count) throw s.Error($"'{t[i]}' needs a value.");
            d[key] = t[i + 1];
        }
        return d;
    }

    private static string Need(State s, Dictionary<string, string> opts, string key) =>
        opts.TryGetValue(key, out var v) ? v : throw s.Error($"'{key}' is required.");

    private static string Arg(State s, List<string> t, int i, string what) =>
        i < t.Count ? t[i] : throw s.Error($"The {what} is missing.");

    private static double Number(State s, string text)
    {
        var v = text.Trim().TrimEnd('%');
        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d)) return d;
        throw s.Error($"'{text}' is not a number.");
    }

    /// <summary>Parses 2s, 1.5s, 45f, 00:00:02:10 or a bare number of seconds into frames.</summary>
    public static long ParseTime(string text, Rational fps)
    {
        var v = text.Trim().ToLowerInvariant();
        if (v.Count(c => c == ':') == 3)
        {
            var p = v.Split(':').Select(x => long.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            return (Rational.FromInt((int)(p[0] * 3600 + p[1] * 60 + p[2])) * fps).Round() + p[3];
        }
        if (v.EndsWith('f')) return long.Parse(v[..^1], CultureInfo.InvariantCulture);
        if (v.EndsWith('s')) v = v[..^1];
        var seconds = double.Parse(v, NumberStyles.Float, CultureInfo.InvariantCulture);
        return (long)Math.Round(seconds * fps.ToDouble());
    }

    private static long Time(State s, string text, Rational fps)
    {
        long f;
        try { f = ParseTime(text, fps); }
        catch (Exception e) when (e is FormatException or OverflowException or IndexOutOfRangeException) { throw s.Error($"'{text}' is not a time. Use 2s, 1.5s, 45f or 00:00:02:10."); }
        if (f < 0) throw s.Error("Times cannot be negative.");
        return f;
    }

    private static string Shorten(string text) => text.Length > 30 ? text[..30] + "…" : text;

    /// <summary>Splits a line into words; "quoted text" is one word (\" inside quotes); '#' starts a comment.</summary>
    public static List<string> Tokenize(string line, int lineNo = 0)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        var hasToken = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '\\' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else sb.Append(ch);
                continue;
            }
            if (ch == '#') break;
            if (ch == '"') { quoted = true; hasToken = true; continue; }
            if (char.IsWhiteSpace(ch))
            {
                if (hasToken) { tokens.Add(sb.ToString()); sb.Clear(); hasToken = false; }
                continue;
            }
            sb.Append(ch);
            hasToken = true;
        }
        if (quoted) throw new ScriptException(lineNo, "A quote is not closed.");
        if (hasToken) tokens.Add(sb.ToString());
        return tokens;
    }

    /// <summary>
    /// A script that rebuilds the active sequence's video edit: places, titles, effects with their current
    /// (non-default) values and transitions. Keyframed values are written at their first keyframe. Useful as a
    /// starting point and for learning the language.
    /// </summary>
    public static string FromTimeline(Project project)
    {
        var seq = project.ActiveSequence;
        var fps = seq.FrameRate.ToDouble();
        string T(long frames) => (frames / fps).ToString("0.###", CultureInfo.InvariantCulture) + "s";
        string Q(string text) => "\"" + text.Replace("\"", "\\\"").Replace("\n", " ") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine($"# {project.Name} — {seq.Name}, generated from the timeline");
        var index = 0;
        var refs = new Dictionary<string, int>();
        var videoTracks = seq.Tracks.Where(t => t.Kind == TrackKind.Video).ToList();
        foreach (var (track, ti) in videoTracks.Select((t, i) => (t, i)))
            foreach (var c in track.Clips)
            {
                if (c.Title is { IsShape: true }) { sb.AppendLine($"# shape at {T(c.Start)} on V{ti + 1} (vector shapes are not scriptable yet)"); continue; }
                index++;
                refs[c.Id] = index;
                if (c.IsTitle) sb.AppendLine($"title {Q(c.Title!.Text)} at {T(c.Start)} length {T(c.Length)} track V{ti + 1}");
                else if (project.FindMedia(c.MediaId) is { } m)
                    sb.AppendLine($"place {Q(m.Name)} at {T(c.Start)} length {T(c.Length)}{(c.SourceIn > 0 ? $" from {T(c.SourceIn)}" : "")} track V{ti + 1}");
                var tr = c.Transform;
                var changed = EffectCatalog.TransformParams
                    .Select(p => (p, v: tr.Get(p.Name).At(0)))
                    .Where(x => Math.Abs(x.v - x.p.Default) > 1e-9).ToList();
                if (changed.Count > 0) sb.AppendLine($"set {string.Join(" ", changed.Select(x => $"{x.p.Name}={x.v.ToString("0.###", CultureInfo.InvariantCulture)}"))} on @{index}");
                foreach (var fx in c.Effects)
                {
                    var def = EffectCatalog.Find(fx.Type);
                    var values = def?.Params.Select(p => (p.Name, v: EffectCatalog.Value(fx, p.Name, 0), p.Default)).Where(x => Math.Abs(x.v - x.Default) > 1e-9)
                        .Select(x => $"{x.Name}={x.v.ToString("0.###", CultureInfo.InvariantCulture)}") ?? [];
                    sb.AppendLine($"effect {fx.Type} {string.Join(" ", values)} on @{index}".Replace("  ", " "));
                }
            }
        foreach (var track in videoTracks)
            foreach (var tr in track.Transitions)
                if (tr.FromClipId is { } from && refs.TryGetValue(from, out var r)) sb.AppendLine($"transition {tr.Type} {T(tr.Duration)} at end of @{r}");
                else if (tr.ToClipId is { } to && refs.TryGetValue(to, out var r2)) sb.AppendLine($"transition {tr.Type} {T(tr.Duration)} at start of @{r2}");
        return sb.ToString();
    }
}
