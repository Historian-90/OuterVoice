using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Config;

namespace OuterVoice.Windows;

/// <summary>
/// The Status page: a live look at everything that decides whether a line plays, plus a
/// "Copy snapshot" button that puts it all on the clipboard for troubleshooting.
/// </summary>
public sealed partial class ConfigWindow
{
    private DateTime snapshotCopiedAt;

    private void DrawStatus()
    {
        var lines = BuildStatus();

        if (ImGui.Button("Copy snapshot"))
        {
            ImGui.SetClipboardText(StatusText(lines));
            snapshotCopiedAt = DateTime.UtcNow;
        }
        ImGui.SameLine();
        if (DateTime.UtcNow - snapshotCopiedAt < TimeSpan.FromSeconds(3))
            ImGui.TextColored(Good, "Copied. Paste it wherever you're asking for help.");
        else
            ImGui.TextColored(Muted, "Copies everything below as text.");
        ImGui.Separator();

        ImGui.BeginChild("##statusbody");
        foreach (var (section, rows) in lines)
        {
            ImGui.Spacing();
            ImGui.TextColored(Accent, section.ToUpperInvariant());
            foreach (var row in rows)
            {
                if (row.Ok is { } ok)
                {
                    ImGui.TextColored(ok ? Good : Bad, ok ? "OK " : "NO ");
                    ImGui.SameLine();
                }
                ImGui.TextUnformatted(row.Label);
                if (row.Detail.Length > 0)
                {
                    ImGui.SameLine();
                    ImGui.PushTextWrapPos();
                    ImGui.TextColored(Muted, row.Detail);
                    ImGui.PopTextWrapPos();
                }
            }
        }
        ImGui.EndChild();
    }

    private sealed record StatusRow(string Label, string Detail = "", bool? Ok = null);

    private List<(string Section, List<StatusRow> Rows)> BuildStatus()
    {
        var cfg = plugin.Configuration;
        var st = plugin.Status;
        var now = DateTime.UtcNow;
        var result = new List<(string, List<StatusRow>)>();

        // Can anything play right now?
        var gate = new List<StatusRow>
        {
            new("Plugin enabled", "", cfg.Enabled),
            new("Watching", st.State, st.State == "Running"),
            new("Not in a cutscene or loading screen", "", !EventWatcher.Suppressed),
        };
        if (cfg.OffInPvp)
            gate.Add(new("Not in PvP", "Settings > Playback: Turn off in PvP", !Plugin.ClientState.IsPvP));
        var background = Speaker.GameSilentInBackground();
        gate.Add(new("Game window active, or allowed to play in the background",
                     background ? "The game isn't the active window and is set to go quiet in the background." : "",
                     !(cfg.FollowGameVolume && background)));
        var vol = plugin.Speaker.GameVolumePercent();
        gate.Add(new("Game volume", cfg.FollowGameVolume ? $"{vol}% (Master x Voice{(vol == 0 ? ", or one is muted" : "")})" : "not followed",
                     vol > 0));
        gate.Add(new("Outer Voice volume", $"{cfg.Volume}%", cfg.Volume > 0));
        var sinceLast = now - plugin.Speaker.LastLineAt;
        var pause = plugin.Speaker.GlobalPauseSeconds;
        gate.Add(new("Pause between lines",
                     sinceLast.TotalSeconds < pause ? $"{pause - sinceLast.TotalSeconds:0} s left of {pause} s" : $"{pause} s, over",
                     sinceLast.TotalSeconds >= pause));
        gate.Add(new("Nothing else playing", "", !plugin.Player.IsPlaying));
        result.Add(("Can a line play right now?", gate));

        // Where you are
        var where = new List<StatusRow>
        {
            new("Place", WorldState.Describe()),
            new("Pose", WorldState.DescribePose(Plugin.ObjectTable.LocalPlayer)),
            new("In combat", Plugin.Condition[ConditionFlag.InCombat] ? "yes" : "no"),
            new("In a duty", WorldState.InDuty() ? "yes" : "no"),
        };
        result.Add(("You", where));

        // Idle
        var freq = cfg.IdleFrequency;
        var idle = new List<StatusRow>
        {
            new("Setting", $"{freq}, after {cfg.IdleMinutes} min standing still (Settings > Chatter)", freq != IdleFrequency.Off),
            new("Standing still for", st.Busy ? "busy (combat or duty), timer reset" : $"{st.StillFor.TotalMinutes:0.0} min",
                !st.Busy && st.StillFor.TotalMinutes >= cfg.IdleMinutes),
            new("Next check", $"in {60 - DateTime.UtcNow.Second} s (once a minute)"),
            new("Last check", st.IdleCheckedAt == default ? st.IdleResult : $"{st.IdleCheckedAt:T}: {st.IdleResult}"),
        };
        if (plugin.Speaker.Pack is { } pack && Plugin.ObjectTable.LocalPlayer is { } me)
        {
            var job = me.ClassJob.ValueNullable?.Abbreviation.ExtractText() ?? "";
            var idleLines = pack.LinesFor(job, "idle");
            var poses = new[] { WorldState.Pose.Standing, WorldState.Pose.Sitting, WorldState.Pose.Swimming }
                .Select(p => $"{p} {idleLines.Count(l => l.PlaysInPose(p))}");
            idle.Add(new("Your idle lines on " + job, string.Join(", ", poses), idleLines.Count > 0));
        }
        result.Add(("Idle lines", idle));

        // Voices
        var voices = st.Voices.Count == 0
            ? new List<StatusRow> { new("Nobody", "No voiced characters here.") }
            : st.Voices.Select(v => new StatusRow(v)).ToList();
        result.Add(("Voices here", voices));

        // Recently
        var recent = new List<StatusRow>();
        recent.Add(plugin.Speaker.LastPlayed is { } p1
            ? new("Last line played", $"{p1.At:T}  {p1.Who}, {p1.Event}: \"{p1.Text}\"")
            : new("Last line played", "none yet"));
        recent.Add(plugin.Speaker.LastMiss is { } m
            ? new("Last line that didn't play", $"{m.At:T}  {m.Who}, {m.Event}: {m.Why}")
            : new("Last line that didn't play", "none yet"));
        recent.Add(new("Last arrival", EventWatcher.LastArrival));
        recent.Add(new("Waiting", $"{st.PendingDutyLines} duty line(s)" +
                                  (st.PendingReply != null ? $", a reply from {st.PendingReply}" : "")));
        result.Add(("Recently", recent));

        return result;
    }

    private string StatusText(List<(string Section, List<StatusRow> Rows)> sections)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Outer Voice {GetType().Assembly.GetName().Version} status, {DateTime.Now:g}");
        foreach (var (section, rows) in sections)
        {
            sb.AppendLine();
            sb.AppendLine($"== {section}");
            foreach (var r in rows)
                sb.AppendLine($"{(r.Ok is { } ok ? (ok ? "[OK] " : "[NO] ") : "")}{r.Label}{(r.Detail.Length > 0 ? ": " + r.Detail : "")}");
        }
        return sb.ToString();
    }
}
