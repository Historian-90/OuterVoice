using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;

namespace OuterVoice.Windows;

/// <summary>
/// The Lines page: moments on the left, sorted into a few topics, and the selected moment on the
/// right with its lines as compact rows that open for editing. Anything you create or pick opens on
/// the right straight away.
/// </summary>
public sealed partial class ConfigWindow
{
    private const string UnusedKey = "__unused";

    /// <summary>The job filter value that lists every line of every job.</summary>
    private const string AllLines = "*";
    private const float ListWidth = 270f;

    /// <summary>The topics the list is sorted into, in order.</summary>
    internal static readonly string[] Topics = ["Combat", "Party & social", "Places", "World", "Idle"];

    /// <summary>The moment shown on the right (or <see cref="UnusedKey"/>).</summary>
    private string? selectedEvent;
    private bool scrollToSelected;

    /// <summary>Filter: only moments with lines that have no audio yet.</summary>
    private bool missingOnly;

    /// <summary>Line rows that are open for editing (key: job/id).</summary>
    private readonly HashSet<string> openLines = new();

    private static string LineKey(Line line) => line.Job + "/" + line.Id;

    /// <summary>Open a moment on the right and scroll the list to it.</summary>
    private void SelectEvent(string name)
    {
        selectedEvent = name;
        scrollToSelected = true;
        pendingTab = "Lines";
    }

    private void DrawLines()
    {
        var pack = plugin.Speaker.Pack;
        if (pack == null)
        {
            ImGui.TextColored(Muted, "Load or create a voice pack on the Voice Pack page first.");
            if (ImGui.Button("Go to Voice Pack")) page = Page.Pack;
            return;
        }

        if (editJob.Length == 0) editJob = AllLines;
        var lines = FilteredLines(pack);

        ImGui.BeginChild("##eventlist", new Vector2(ListWidth, 0), true);
        DrawEventList(pack, lines);
        ImGui.EndChild();

        ImGui.SameLine();
        ImGui.BeginChild("##eventdetail", Vector2.Zero, true);
        DrawEventDetail(pack, lines);
        ImGui.EndChild();

        if (deleteCustom != null)
        {
            if (selectedEvent == deleteCustom.Id) selectedEvent = null;
            pack.CustomEvents.Remove(deleteCustom);
            editingCustom.Remove(deleteCustom.Id);
            deleteCustom = null;
            Changed();
        }
    }

    // ---- Topics ------------------------------------------------------------------------------

    /// <summary>Where a moment sits in the list: its topic, and the folding group inside it (if any).</summary>
    private static (string Topic, string? Group) TopicOf(VoicePack pack, KnownEvents.Info ev)
    {
        if (ev.IsCustom && pack.CustomEvents.FirstOrDefault(c => c.Id == ev.Name) is { } custom)
            return CustomTopic(pack, custom);
        if (ev.Jobs != null) return ("Combat", null);
        return ev.Category switch
        {
            "Social" or "Treasure" => ("Party & social", null),
            "Places" => ("Places", ev.Group),
            "Weather" => ("World", "Weather"),
            "Time of day" => ("World", "Time of day"),
            "State" => ("World", null),
            "Idle" => ("Idle", null),
            _ => ("Combat", null),
        };
    }

    /// <summary>
    /// A moment you made: its "Shows under" if that's a topic; else the topic of the built-in moment
    /// it's a variant of, or the one its conditions fit. Any other group name becomes a folding group.
    /// </summary>
    private static (string Topic, string? Group) CustomTopic(VoicePack pack, CustomEvent custom)
    {
        var cat = custom.Category.Trim();
        if (Topics.FirstOrDefault(t => t.Equals(cat, StringComparison.OrdinalIgnoreCase)) is { } topic)
            return (topic, null);
        var group = cat.Length > 0 && !cat.Equals("Variants", StringComparison.OrdinalIgnoreCase) ? cat : null;

        if (custom.AllConditions.FirstOrDefault(c => c.Type == ConditionType.BuiltIn) is { } builtIn &&
            KnownEvents.Get(builtIn.Value) is { } baseEvent)
        {
            var (baseTopic, baseGroup) = TopicOf(pack, baseEvent);
            return (baseTopic, group ?? baseGroup);
        }
        return (InferTopic(custom), group);
    }

    /// <summary>The topic a made-up moment's first telling condition points to.</summary>
    private static string InferTopic(CustomEvent custom)
    {
        foreach (var c in custom.AllConditions)
        {
            switch (c.Type)
            {
                case ConditionType.Cast or ConditionType.UseAction or ConditionType.Status or ConditionType.Dies
                    or ConditionType.GetsRaised or ConditionType.LowHp or ConditionType.InCombat or ConditionType.WeaponDrawn:
                    return "Combat";
                case ConditionType.Emote or ConditionType.Moodle or ConditionType.JoinParty or ConditionType.PlayerJoins
                    or ConditionType.OpenCoffer:
                    return "Party & social";
                case ConditionType.Place:
                    return "Places";
                case ConditionType.Weather or ConditionType.TimeOfDay or ConditionType.State:
                    return "World";
                case ConditionType.Idle:
                    return "Idle";
            }
        }
        return "Party & social";
    }

    // ---- Left: filters, search, the list, and the add button ---------------------------------

    /// <summary>
    /// The lines the list and detail show for the job filter: all lines, only Every job lines,
    /// or what plays on one job (its own lines plus Every job lines).
    /// </summary>
    private List<Line> FilteredLines(VoicePack pack)
    {
        IEnumerable<Line> Of(string job) => pack.Jobs.TryGetValue(job, out var l) ? l : Enumerable.Empty<Line>();
        return editJob switch
        {
            AllLines => pack.Jobs.Values.SelectMany(l => l).ToList(),
            VoicePack.SharedJob => Of(VoicePack.SharedJob).ToList(),
            _ => Of(editJob).Concat(Of(VoicePack.SharedJob).Where(l => l.PlaysOn(editJob))).ToList(),
        };
    }

    /// <summary>Moments that make sense for the filter (job abilities only for their jobs).</summary>
    private bool EventShown(KnownEvents.Info ev) => editJob == AllLines || ev.AppliesTo(editJob);

    private void DrawEventList(VoicePack pack, List<Line> lines)
    {
        DrawFilterChips(pack, lines);

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##linesearch", "Search moments and lines...", ref lineSearch, 64);

        // Leave room at the bottom for the button and the checkbox.
        var footer = ImGui.GetFrameHeightWithSpacing() * 2 + ImGui.GetStyle().ItemSpacing.Y;
        ImGui.BeginChild("##rows", new Vector2(0, -footer));
        DrawEventRows(pack, lines);
        ImGui.EndChild();

        ImGui.Separator();
        if (ImGui.Button("+ Add a moment", new Vector2(-1, 0)))
        {
            pickerSearch = string.Empty;
            ImGui.OpenPopup("##eventpicker");
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Pick a ready-made moment (a wipe, Kugane, rain...) or make your own from conditions.");
        DrawEventPicker(pack, lines);

        var showAll = !plugin.Configuration.LinesHideEmpty;
        if (ImGui.Checkbox("Show moments with no lines", ref showAll))
        {
            plugin.Configuration.LinesHideEmpty = !showAll;
            plugin.Configuration.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Off: only moments you've written lines for, and ones you made.");
    }

    /// <summary>
    /// Chips across the top: which job's lines to show, and "needs work" filters (no audio, unused).
    /// A job shows what plays on it: its own lines plus Every job lines.
    /// </summary>
    private void DrawFilterChips(VoicePack pack, List<Line> lines)
    {
        var row = new ChipRow();

        if (row.Chip("All", editJob == AllLines, "Every line, whatever job it plays on.")) editJob = AllLines;
        if (row.Chip("Every job", editJob == VoicePack.SharedJob, "Only lines that play on every job.")) editJob = VoicePack.SharedJob;

        // Jobs that have lines, plus the one you're on.
        var jobs = pack.Jobs.Where(j => j.Key != VoicePack.SharedJob && j.Value.Count > 0).Select(j => j.Key).ToList();
        foreach (var line in pack.Jobs.Values.SelectMany(l => l))
            foreach (var j in line.OnlyJobs)
                if (!jobs.Contains(j, StringComparer.OrdinalIgnoreCase)) jobs.Add(j.ToUpperInvariant());
        if (EventWatcher.CurrentJob() is { } cur && !jobs.Contains(cur)) jobs.Add(cur);
        foreach (var j in jobs.OrderBy(j => Array.IndexOf(KnownEvents.Jobs, j)))
            if (row.Chip(j, j == editJob, $"What plays on {j}: its own lines plus Every job lines.")) editJob = j;

        row.Break();
        var missing = lines.Count(l => l.AudioPath == null && !pack.IsUnused(l));
        if (missing > 0 || missingOnly)
        {
            if (row.Chip($"No audio ({missing})", missingOnly, "Only moments with lines that don't have a recording yet.", Warn))
                missingOnly = !missingOnly;
        }
        var unused = lines.Count(pack.IsUnused);
        if (unused > 0)
        {
            if (row.Chip($"Unused ({unused})", selectedEvent == UnusedKey,
                         "Lines whose moment no longer exists, so they never play. Move or delete them.", Bad))
                selectedEvent = selectedEvent == UnusedKey ? null : UnusedKey;
        }
        ImGui.Spacing();
    }

    /// <summary>Lays out small rounded toggle chips, wrapping to a new row when one won't fit.</summary>
    private sealed class ChipRow
    {
        private readonly float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        private bool first = true;

        /// <summary>Starts the next chip on a new row.</summary>
        public void Break() => first = true;

        public bool Chip(string label, bool on, string? tip = null, Vector4? tint = null)
        {
            var style = ImGui.GetStyle();
            var width = ImGui.CalcTextSize(label).X + style.FramePadding.X * 2;
            if (!first && ImGui.GetItemRectMax().X + style.ItemSpacing.X + width <= right)
                ImGui.SameLine();
            first = false;

            var color = tint ?? Accent;
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 10f);
            ImGui.PushStyleColor(ImGuiCol.Button, on ? color with { W = 0.55f } : new Vector4(0.5f, 0.5f, 0.5f, 0.18f));
            ImGui.PushStyleColor(ImGuiCol.ButtonHovered, color with { W = on ? 0.7f : 0.35f });
            ImGui.PushStyleColor(ImGuiCol.ButtonActive, color with { W = 0.8f });
            var clicked = ImGui.SmallButton(label);
            ImGui.PopStyleColor(3);
            ImGui.PopStyleVar();
            if (tip != null && ImGui.IsItemHovered()) ImGui.SetTooltip(tip);
            return clicked;
        }
    }

    /// <summary>One topic's contents: moments, and folding groups of moments, in order.</summary>
    private sealed class TopicBlock(string topic)
    {
        public string Topic { get; } = topic;
        public List<(string? Group, List<KnownEvents.Info> Events)> Items { get; } = new();

        public void Add(string? group, KnownEvents.Info ev)
        {
            if (group != null && Items.FirstOrDefault(i => i.Group == group) is { Events: { } list })
            {
                list.Add(ev);
                return;
            }
            Items.Add((group, new List<KnownEvents.Info> { ev }));
        }
    }

    /// <summary>Everything the list shows for the filters, by topic.</summary>
    private List<TopicBlock> BuildTopics(VoicePack pack, List<Line> jobLines)
    {
        var q = lineSearch.Trim();
        var showAll = !plugin.Configuration.LinesHideEmpty;

        bool Shown(KnownEvents.Info ev)
        {
            var evLines = jobLines.Where(l => l.Event == ev.Name);
            if (missingOnly && !evLines.Any(l => l.AudioPath == null)) return false;
            if (q.Length > 0)
                return ev.Label.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                       ev.Trigger.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                       evLines.Any(l => l.Text.Contains(q, StringComparison.OrdinalIgnoreCase));
            if (ev.Name == selectedEvent) return true;
            return ev.IsCustom || showAll || evLines.Any();
        }

        // Built-in moments first (in their usual order), then yours by name.
        var events = pack.AllEvents()
                         .Where(e => EventShown(e) || jobLines.Any(l => l.Event == e.Name))
                         .Where(Shown)
                         .OrderBy(e => e.IsCustom)
                         .ThenBy(e => e.IsCustom ? e.Label : string.Empty, StringComparer.OrdinalIgnoreCase)
                         .ToList();

        var blocks = Topics.Select(t => new TopicBlock(t)).ToList();
        foreach (var ev in events)
        {
            var (topic, group) = TopicOf(pack, ev);
            blocks.First(b => b.Topic == topic).Add(group, ev);
        }
        return blocks.Where(b => b.Items.Count > 0).ToList();
    }

    /// <summary>Shorter names in the list: "City: Kugane" is just "Kugane" under Cities.</summary>
    private static string RowLabel(KnownEvents.Info ev) =>
        ev.Name == "zone_city" ? "Any city"
        : ev.Label.StartsWith("City: ", StringComparison.Ordinal) ? ev.Label[6..]
        : ev.Label;

    private void DrawEventRows(VoicePack pack, List<Line> jobLines)
    {
        var blocks = BuildTopics(pack, jobLines);
        if (blocks.Count == 0)
        {
            ImGui.PushTextWrapPos();
            ImGui.TextColored(Muted, lineSearch.Trim().Length > 0 || missingOnly
                ? "Nothing matches."
                : "No lines yet. Click \"+ Add a moment\" below to start.");
            ImGui.PopTextWrapPos();
            return;
        }

        var searching = lineSearch.Trim().Length > 0 || missingOnly;
        foreach (var block in blocks)
        {
            ImGui.Spacing();
            ImGui.TextColored(Accent, block.Topic.ToUpperInvariant());

            foreach (var (group, events) in block.Items)
            {
                if (group == null)
                {
                    foreach (var ev in events) DrawEventRow(pack, jobLines, ev);
                    continue;
                }

                // A folding group: open while searching or when it holds the open moment.
                if (searching || (scrollToSelected && events.Any(e => e.Name == selectedEvent)))
                    ImGui.SetNextItemOpen(true, ImGuiCond.Always);
                var count = jobLines.Count(l => events.Any(e => e.Name == l.Event));
                var label = count > 0 ? $"{group}  ({count})" : group;
                if (ImGui.TreeNodeEx($"{label}##grp_{block.Topic}_{group}",
                                     ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.NoTreePushOnOpen))
                {
                    ImGui.Indent(10);
                    foreach (var ev in events) DrawEventRow(pack, jobLines, ev);
                    ImGui.Unindent(10);
                }
            }
        }
    }

    /// <summary>One moment in the list: its name, a pencil if you made it, line count and audio dot.</summary>
    private void DrawEventRow(VoicePack pack, List<Line> jobLines, KnownEvents.Info ev)
    {
        var evLines = jobLines.Where(l => l.Event == ev.Name).ToList();
        var recorded = evLines.Count(l => l.AudioPath != null);
        var custom = ev.IsCustom ? pack.CustomEvents.FirstOrDefault(c => c.Id == ev.Name) : null;

        var label = custom != null ? custom.Name : RowLabel(ev);
        if (custom is { Enabled: false }) label += " (off)";

        var selected = selectedEvent == ev.Name;
        if (ImGui.Selectable($"  {label}##row_{ev.Name}", selected))
            selectedEvent = ev.Name;
        if (selected && scrollToSelected)
        {
            ImGui.SetScrollHereY(0.4f);
            scrollToSelected = false;
        }
        if (ImGui.IsItemHovered() && ev.Trigger.Length > 0)
            ImGui.SetTooltip(custom != null ? $"Made by you. {ev.Trigger}" : ev.Trigger);

        var drawList = ImGui.GetWindowDrawList();
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var midY = (min.Y + max.Y) / 2;

        // Right side: a pencil for moments you made, the line count, and a dot
        // (filled = all recorded, hollow = some aren't).
        var x = max.X - 9;
        if (evLines.Count > 0)
        {
            var dotColor = ImGui.GetColorU32(recorded == evLines.Count ? Good : Warn);
            var center = new Vector2(x, midY);
            if (recorded == evLines.Count) drawList.AddCircleFilled(center, 4f, dotColor);
            else drawList.AddCircle(center, 4f, dotColor, 0, 1.5f);
            var count = evLines.Count.ToString();
            var w = ImGui.CalcTextSize(count).X;
            x -= 13 + w;
            drawList.AddText(new Vector2(x, min.Y), ImGui.GetColorU32(Muted), count);
        }
        if (custom != null)
        {
            ImGui.PushFont(UiBuilder.IconFont);
            var pen = FontAwesomeIcon.PencilAlt.ToIconString();
            var size = ImGui.CalcTextSize(pen);
            x -= size.X + 6;
            drawList.AddText(new Vector2(x, midY - size.Y / 2), ImGui.GetColorU32(Accent), pen);
            ImGui.PopFont();
        }
    }

    // ---- Right: the selected moment ----------------------------------------------------------

    private void DrawEventDetail(VoicePack pack, List<Line> jobLines)
    {
        if (selectedEvent == UnusedKey)
        {
            DrawUnusedLines(pack, jobLines);
            return;
        }

        var ev = selectedEvent == null ? null : pack.AllEvents().FirstOrDefault(e => e.Name == selectedEvent);
        if (ev == null)
        {
            selectedEvent = null;
            DrawLinesWelcome();
            return;
        }

        // Title and play button.
        ImGui.SetWindowFontScale(1.3f);
        ImGui.TextUnformatted(ev.Label);
        ImGui.SetWindowFontScale(1f);
        var evLines = jobLines.Where(l => l.Event == ev.Name).ToList();
        if (evLines.Count > 0)
        {
            ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - 70);
            if (ImGui.Button("Play##testev", new Vector2(70, 0)))
                plugin.Speaker.Test(ev.Name, TestJob(ev, evLines));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Play one of these lines now (even out of combat).");
        }
        ImGui.TextColored(Muted, EventPath(pack, ev));
        ImGui.Spacing();

        if (ev.IsCustom && pack.CustomEvents.FirstOrDefault(c => c.Id == ev.Name) is { } custom)
        {
            if (custom.VariantOf is { } baseName && KnownEvents.Get(baseName) is { } baseEvent)
            {
                ImGui.TextColored(Muted, "Variant of:");
                ImGui.SameLine();
                if (ImGui.SmallButton($"{baseEvent.Label}##base"))
                    SelectEvent(baseEvent.Name);
                ImGui.SameLine();
                ImGui.TextColored(Muted, "Plays instead of it when the conditions below are true.");
            }
            DrawCustomTrigger(pack, custom);
        }
        else
        {
            ImGui.PushTextWrapPos();
            ImGui.TextUnformatted(ev.Trigger);
            if (CategoryNote(ev.Category) is { } note)
                ImGui.TextColored(Muted, note);
            ImGui.PopTextWrapPos();
            var triggerInfo = JobTriggers.Describe(ev.Name, TestJob(ev, evLines));
            if (triggerInfo.Length > 0)
            {
                ImGui.SameLine();
                InfoMarker(triggerInfo);
            }

            if (ImGui.SmallButton("Make a variant"))
                CreateCustomEvent(pack, ev);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Your own version of this moment with extra conditions (a Moodle, a place, the time...).\n" +
                                 "When they're true, the variant's lines play instead of these.");
            var variants = pack.CustomEvents.Where(c => c.VariantOf == ev.Name).ToList();
            if (variants.Count > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(Muted, "Variants:");
                foreach (var v in variants)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton($"{v.Name}##v_{v.Id}"))
                        SelectEvent(v.Id);
                }
            }
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        if (evLines.Count == 0)
            ImGui.TextColored(Muted, editJob == AllLines ? "No lines yet." : $"No lines for {JobLabel(editJob)} yet.");

        Line? toDelete = null;
        foreach (var line in evLines)
            if (DrawLineRow(pack, line, ev))
                toDelete = line;
        if (toDelete != null)
        {
            if (pack.Jobs.TryGetValue(toDelete.Job, out var list)) list.Remove(toDelete);
            openLines.Remove(LineKey(toDelete));
            Changed();
        }

        // Lines this filter hides.
        if (editJob != AllLines)
        {
            var hidden = pack.Jobs.Values.SelectMany(l => l).Count(l => l.Event == ev.Name) - evLines.Count;
            if (hidden > 0)
            {
                ImGui.TextColored(Muted, hidden == 1 ? "1 more line on other jobs." : $"{hidden} more lines on other jobs.");
                ImGui.SameLine();
                if (ImGui.SmallButton("Show all jobs"))
                    editJob = AllLines;
            }
        }

        ImGui.Spacing();
        if (evLines.Count is > 0 and < 4)
        {
            ImGui.PushTextWrapPos();
            ImGui.TextColored(Muted,
                "Tip: each time this plays, a line is picked at random (the same one for everyone nearby), " +
                "so with only a few lines you'll hear repeats. Moments that come up often, like bursts, idle, " +
                "weather or duty start, sound best with 4 or more lines.");
            ImGui.PopTextWrapPos();
        }
        if (ImGui.Button("+ Add line"))
            AddLine(pack, ev.Name);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(editJob is AllLines or VoicePack.SharedJob
                ? "The new line plays on every job. Change it with the job box on the line."
                : $"The new line plays on {editJob}. Change it with the job box on the line.");
    }

    /// <summary>
    /// One line as a compact row: play (or a hollow dot if there's no audio yet), the text, and chips
    /// for anything that isn't the default. Click it to open the full editor underneath.
    /// Returns true if the user asked to delete it.
    /// </summary>
    private bool DrawLineRow(VoicePack pack, Line line, KnownEvents.Info ev)
    {
        var key = LineKey(line);
        var empty = string.IsNullOrWhiteSpace(line.Text) && line.AudioPath == null;
        var open = openLines.Contains(key) || empty;
        ImGui.PushID("row" + key);

        // Play, or a hollow dot standing in for it.
        var buttonSize = new Vector2(ImGui.GetFrameHeight());
        if (line.AudioPath != null)
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Play, buttonSize))
            {
                var length = plugin.Player.Play(line.AudioPath, plugin.Configuration.Volume, 99);
                if (plugin.Configuration.LipSync)
                    plugin.Lips.Start(Plugin.ObjectTable.LocalPlayer?.EntityId ?? 0, length);
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Play this line.");
        }
        else
        {
            ImGui.Dummy(buttonSize);
            var c = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
            ImGui.GetWindowDrawList().AddCircle(c, 5f, ImGui.GetColorU32(Warn), 0, 1.5f);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("No audio yet. Open the line to add a recording.");
        }

        // Chips for what isn't default.
        var chips = new List<(string Text, Vector4 Color)>();
        if (line.JobsLabel != "Every job" || ev.Jobs != null) chips.Add((line.JobsLabel, Accent));
        if (line.Weight > 1) chips.Add(($"x{line.Weight}", Muted));
        if (ev.Name == "idle" && line.IdlePoses.Count > 0) chips.Add((string.Join(", ", line.IdlePoses), Muted));
        if (ev.SupportsInitial && line.Initial) chips.Add(("Initial", Muted));
        var style = ImGui.GetStyle();
        var chipsWidth = chips.Sum(c => ImGui.CalcTextSize(c.Text).X + style.FramePadding.X * 2 + style.ItemSpacing.X);

        // The text, cut to fit on one row.
        ImGui.SameLine();
        var textWidth = Math.Max(60, ImGui.GetContentRegionAvail().X - chipsWidth);
        var shown = string.IsNullOrWhiteSpace(line.Text) ? "(no text)" : line.Text.ReplaceLineEndings(" ");
        shown = Ellipsize(shown, textWidth - style.FramePadding.X * 2);
        ImGui.AlignTextToFramePadding();
        if (ImGui.Selectable($"{shown}##text", open, ImGuiSelectableFlags.None, new Vector2(textWidth, ImGui.GetFrameHeight())))
        {
            if (!openLines.Remove(key)) openLines.Add(key);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(open ? "Click to close." : "Click to edit this line.");

        foreach (var (text, color) in chips)
        {
            ImGui.SameLine();
            ChipLabel(text, color);
        }

        var delete = false;
        if (open)
        {
            ImGui.Indent(buttonSize.X + style.ItemSpacing.X);
            delete = DrawLine(pack, line, ev);
            ImGui.Unindent(buttonSize.X + style.ItemSpacing.X);
            ImGui.Spacing();
        }
        ImGui.PopID();
        return delete;
    }

    /// <summary>A small rounded label that looks like a chip but isn't clickable.</summary>
    private static void ChipLabel(string text, Vector4 color)
    {
        var pad = ImGui.GetStyle().FramePadding;
        var size = ImGui.CalcTextSize(text) + new Vector2(pad.X * 2, 0);
        var height = ImGui.GetFrameHeight();
        var pos = ImGui.GetCursorScreenPos();
        var drawList = ImGui.GetWindowDrawList();
        var textHeight = ImGui.GetTextLineHeight();
        var top = pos.Y + (height - textHeight - 4) / 2;
        drawList.AddRectFilled(new Vector2(pos.X, top), new Vector2(pos.X + size.X, top + textHeight + 4),
                               ImGui.GetColorU32(color with { W = 0.22f }), 8f);
        drawList.AddText(new Vector2(pos.X + pad.X, top + 2), ImGui.GetColorU32(color with { W = 1f }), text);
        ImGui.Dummy(new Vector2(size.X, height));
    }

    /// <summary>Cuts text to fit a width, ending with "...".</summary>
    private static string Ellipsize(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width) return text;
        int lo = 0, hi = text.Length;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) / 2;
            if (ImGui.CalcTextSize(text[..mid] + "...").X <= width) lo = mid;
            else hi = mid - 1;
        }
        return text[..lo].TrimEnd() + "...";
    }

    /// <summary>The job Play tests with: the filter's job, else the one you're on, else a job that has lines.</summary>
    private string TestJob(KnownEvents.Info ev, List<Line> evLines)
    {
        if (editJob is not (AllLines or VoicePack.SharedJob)) return editJob;
        if (EventWatcher.CurrentJob() is { } cur && (ev.Jobs == null || ev.Jobs.Contains(cur))) return cur;
        return evLines.FirstOrDefault(l => l.Job != VoicePack.SharedJob)?.Job ?? ev.Jobs?.FirstOrDefault() ?? VoicePack.SharedJob;
    }

    private void DrawLinesWelcome()
    {
        ImGui.PushTextWrapPos();
        ImGui.TextUnformatted("Pick a moment on the left to see and edit its lines.");
        ImGui.Spacing();
        ImGui.TextColored(Muted, "+ Add a moment: start lines for a ready-made moment (a wipe, arriving in Kugane, rain, " +
                                 "a coffer...), or make your own from conditions (an emote, a buff, a Moodle, a place, the time...).");
        ImGui.TextColored(Muted, "Make a variant (on any ready-made moment): your own version of it that plays when extra conditions are true.");
        ImGui.Spacing();
        ImGui.TextColored(Muted, "The chips at the top filter by job. A job shows its own lines plus lines that play on every job.");
        ImGui.TextColored(Muted, "Click a line to edit it. Lines without a recording have a hollow dot.");
        ImGui.PopTextWrapPos();
    }

    /// <summary>"World > Weather", "Combat", "Places > Cities · made by you".</summary>
    private static string EventPath(VoicePack pack, KnownEvents.Info ev)
    {
        var (topic, group) = TopicOf(pack, ev);
        var path = group != null ? $"{topic} > {group}" : topic;
        if (ev.Jobs != null) path += " > Job abilities";
        return ev.IsCustom ? path + "  ·  made by you" : path;
    }

    /// <summary>The extra explanation a kind of ready-made moment needs.</summary>
    private string? CategoryNote(string? category) => category switch
    {
        "Weather" => "Plays when the weather changes while you're out in the world, or when you arrive somewhere with " +
                     "inclement weather you weren't already in. Not in duties or combat. One voice in the party comments.",
        "Idle" => $"Plays now and then after {plugin.Configuration.IdleMinutes}+ minutes standing still, out of combat and " +
                  $"duties (how often: Settings, currently {plugin.Configuration.IdleFrequency}).",
        "Places" => "Plays when you (or a friend, arriving where you are) arrive in a different kind of place. A city " +
                    "without its own lines plays Any city; Home plays House/Apartment if it has none. Homes: Settings.",
        "State" => "Plays when you (or a friend near you) start doing something, outside duties and combat. Friends' " +
                   "diving, flying and fishing can't be seen, so those only play for you.",
        "Time of day" => "Eorzea time: Dawn 5:00, Morning 7:00, Day 12:00, Dusk 17:00, Evening 19:00, Night 22:00. One voice " +
                  "in the party comments; not in duties or combat. 30-minute cooldown.",
        _ => null,
    };
}
