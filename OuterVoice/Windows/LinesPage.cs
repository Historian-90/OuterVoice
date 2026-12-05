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
        ImGui.InputTextWithHint("##linesearch", "Search, e.g. rain, wipe, Kugane...", ref lineSearch, 64);

        // Leave room at the bottom for the button and the checkbox.
        var footer = ImGui.GetFrameHeightWithSpacing() * 2 + ImGui.GetStyle().ItemSpacing.Y;
        ImGui.BeginChild("##rows", new Vector2(0, -footer));
        DrawEventRows(pack, lines);
        ImGui.EndChild();

        ImGui.Separator();
        if (ImGui.Button("+ New moment", new Vector2(-1, 0)))
            CreateCustomEvent(pack, null);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Make your own moment from conditions: using an action (Manaward...), a buff, an emote,\n" +
                             "a Moodle, a place, the time, a player joining...");

        var showAll = !plugin.Configuration.LinesHideEmpty;
        if (ImGui.Checkbox("Show empty moments", ref showAll))
        {
            plugin.Configuration.LinesHideEmpty = !showAll;
            plugin.Configuration.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Also list the ready-made moments you haven't written lines for (greyed out).\n" +
                             "Searching always finds them, so you can type \"rain\" and start writing.");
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

        // Your current job and the one you picked get chips; every other job is under "Jobs...".
        var cur = EventWatcher.CurrentJob();
        if (cur != null && row.Chip(cur, editJob == cur, $"What plays on {cur} (your job now): its own lines plus Every job lines."))
            editJob = cur;
        if (editJob is not (AllLines or VoicePack.SharedJob) && editJob != cur)
            row.Chip(editJob, true, $"What plays on {editJob}: its own lines plus Every job lines.");
        if (row.Chip("Jobs...", false, "Show what plays on another job."))
            ImGui.OpenPopup("##jobfilter");
        if (ImGui.BeginPopup("##jobfilter"))
        {
            var withLines = pack.Jobs.Where(j => j.Value.Count > 0).Select(j => j.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var line in pack.Jobs.Values.SelectMany(l => l)) withLines.UnionWith(line.OnlyJobs);
            foreach (var (role, jobs) in KnownEvents.Roles)
            {
                ImGui.TextColored(Muted, role);
                foreach (var j in jobs)
                {
                    ImGui.SameLine();
                    if (!withLines.Contains(j)) ImGui.PushStyleColor(ImGuiCol.Text, Muted);
                    if (ImGui.Selectable($"{j}##jf", j == editJob, ImGuiSelectableFlags.None, new Vector2(34, 0)))
                    {
                        editJob = j;
                        ImGui.CloseCurrentPopup();
                    }
                    if (!withLines.Contains(j)) ImGui.PopStyleColor();
                }
            }
            ImGui.TextColored(Muted, "Greyed-out jobs have no lines of their own yet.");
            ImGui.EndPopup();
        }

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

        /// <summary>The next chip may go on the same row as whatever was drawn just before.</summary>
        public void Continue() => first = false;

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
                : "No lines yet. Search for a moment above (rain, wipe, Kugane...), tick Show empty moments, " +
                  "or click \"+ New moment\" to make your own.");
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
        var empty = evLines.Count == 0 && custom == null;
        if (empty) ImGui.PushStyleColor(ImGuiCol.Text, Muted);
        if (ImGui.Selectable($"  {label}##row_{ev.Name}", selected))
            selectedEvent = ev.Name;
        if (empty) ImGui.PopStyleColor();
        if (selected && scrollToSelected)
        {
            ImGui.SetScrollHereY(0.4f);
            scrollToSelected = false;
        }
        if (ImGui.IsItemHovered() && ev.Trigger.Length > 0)
            ImGui.SetTooltip(custom != null ? $"Made by you. {ev.Trigger}"
                             : empty ? $"{ev.Trigger}\nNo lines yet: click to start writing."
                             : ev.Trigger);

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
            var triggerInfo = JobAbilityEditable(ev.Name) ? string.Empty : JobTriggers.Describe(ev.Name, TestJob(ev, evLines));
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

        // The whole moment's "only when" / "except" chips.
        {
            var rules = pack.RulesFor(ev.Name);
            var row = new ChipRow();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Muted, "Every line here");
            row.Continue();
            if (rules.IsEmpty) row.Chip("plays anywhere##anywhere", false, "Add a chip below to limit where this moment's lines play.", Muted);
            var edit = pack.EditRules(ev.Name);
            DrawRuleChips(row, edit.When, edit.Except, "moment");
        }

        if (JobAbilityEditable(ev.Name))
            DrawAbilityTriggers(pack, ev);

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
        var rules = line.When.Where(c => c.IsComplete).Select(c => (CustomEvent.Describe(c), Accent))
                        .Concat(line.Except.Where(c => c.IsComplete).Select(c => ("not " + CustomEvent.Describe(c), Bad)))
                        .ToList();
        if (rules.Count > 2)
        {
            chips.Add(rules[0]);
            chips.Add(($"+{rules.Count - 1} more", Muted));
        }
        else chips.AddRange(rules);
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
        ImGui.TextColored(Muted, "To write for a ready-made moment (a wipe, arriving in Kugane, rain, a coffer...), search for it " +
                                 "or tick Show empty moments, click it, then + Add line.");
        ImGui.TextColored(Muted, "+ New moment: make your own from conditions (using an action like Manaward, a buff, an emote, " +
                                 "a Moodle, a place, the time...).");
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

    // ---- Chips: "only when" and "except" -------------------------------------------------------

    private static readonly (ConditionType Type, string Label)[] ChipKinds =
    [
        (ConditionType.Job, "Job"),
        (ConditionType.Pose, "Pose (standing, sitting...)"),
        (ConditionType.Place, "Place"),
        (ConditionType.TimeOfDay, "Time of day"),
        (ConditionType.Weather, "Weather"),
        (ConditionType.State, "Doing (mounted, crafting...)"),
        (ConditionType.Moodle, "Has Moodle"),
        (ConditionType.Status, "Has status"),
    ];

    /// <summary>A chip just added, whose editor should open (its list and index).</summary>
    private (List<CustomCondition> List, int Index)? openChip;

    /// <summary>
    /// "Only when" chips (purple) and "except" chips (red) after whatever the row already holds,
    /// plus a "+" to add one. Click a chip to change or remove it.
    /// </summary>
    private void DrawRuleChips(ChipRow row, List<CustomCondition> when, List<CustomCondition> except, string id)
    {
        ImGui.PushID(id);
        DrawChipList(row, when, "when", false);
        DrawChipList(row, except, "except", true);

        if (row.Chip("+##addchip", false, "Only when... / except when...: limit where this plays."))
            ImGui.OpenPopup("##addchippop");
        if (ImGui.BeginPopup("##addchippop"))
        {
            foreach (var (list, title, isExcept) in new[] { (when, "Only when...", false), (except, "Except when...", true) })
            {
                ImGui.TextColored(isExcept ? Bad : Accent, title);
                foreach (var (type, label) in ChipKinds)
                {
                    if (!ImGui.Selectable($"  {label}##{title}{type}")) continue;
                    var value = type == ConditionType.Job ? EventWatcher.CurrentJob() ?? "PLD" : CustomCondition.DefaultValue(type);
                    list.Add(new CustomCondition { Type = type, Value = value });
                    openChip = (list, list.Count - 1);
                    Changed();
                }
                ImGui.Spacing();
            }
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private void DrawChipList(ChipRow row, List<CustomCondition> list, string id, bool isExcept)
    {
        int? remove = null;
        for (var i = 0; i < list.Count; i++)
        {
            var c = list[i];
            ImGui.PushID($"{id}{i}");
            var label = (isExcept ? "except " : "") + (c.IsComplete ? CustomEvent.Describe(c) : "(not set)");
            if (row.Chip(label + "##chip", true, "Click to change or remove.", isExcept ? Bad : Accent) ||
                (openChip is { } o && ReferenceEquals(o.List, list) && o.Index == i))
            {
                openChip = null;
                ImGui.OpenPopup("##chipedit");
            }
            if (ImGui.BeginPopup("##chipedit"))
            {
                ImGui.TextColored(isExcept ? Bad : Accent, isExcept ? "Except when" : "Only when");
                ImGui.SameLine();
                ImGui.TextUnformatted(ChipKinds.FirstOrDefault(k => k.Type == c.Type).Label ?? ConditionLabels[(int)c.Type]);
                if (ConditionHints[(int)c.Type] is { Length: > 0 } hint && c.Type is ConditionType.Moodle or ConditionType.Status)
                {
                    var v = c.Value;
                    ImGui.SetNextItemWidth(220);
                    if (ImGui.InputTextWithHint("##value", hint, ref v, 64))
                    {
                        c.Value = v;
                        Changed();
                    }
                }
                else
                {
                    DrawConditionValue(c);
                }
                if (ImGui.SmallButton("Remove"))
                {
                    remove = i;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            ImGui.PopID();
        }
        if (remove is { } r)
        {
            list.RemoveAt(r);
            Changed();
        }
    }

    // ---- Job abilities: what sets them off ---------------------------------------------------

    /// <summary>Job abilities whose trigger is a list of buffs (Burst, Big heal, Stance...), so it can be edited.</summary>
    private static bool JobAbilityEditable(string eventName) =>
        JobTriggers.All.Any(t => t.Event == eventName && t.Kind == TriggerKind.SelfStatus);

    private string abilityDraft = string.Empty;
    private bool abilityDraftIsAction = true;

    /// <summary>
    /// Per job: the buffs that set this moment off when they go up on you, and the actions that set it
    /// off when you use them. Built-in lists can be changed; Reset goes back to them.
    /// </summary>
    private void DrawAbilityTriggers(VoicePack pack, KnownEvents.Info ev)
    {
        var jobs = (ev.Jobs ?? []).Where(j => editJob is AllLines or VoicePack.SharedJob || j == editJob).ToList();
        if (jobs.Count == 0) return;

        ImGui.Spacing();
        var flags = jobs.Count <= 3 ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;
        if (!ImGui.TreeNodeEx($"What sets it off ({string.Join(", ", jobs)})##abil", flags | ImGuiTreeNodeFlags.SpanAvailWidth))
            return;

        foreach (var job in jobs)
        {
            ImGui.PushID("abil" + job);
            var mine = pack.AbilityTriggerFor(ev.Name, job);
            var builtIn = JobTriggers.All.Where(t => t.Event == ev.Name && t.Job == job && t.Kind == TriggerKind.SelfStatus).ToList();
            var statuses = mine?.Statuses ?? builtIn.SelectMany(t => t.Statuses).ToList();
            var actions = mine?.Actions ?? builtIn.SelectMany(t => t.Casts ?? []).ToList();

            AbilityTrigger Edit()
            {
                if (pack.AbilityTriggerFor(ev.Name, job) is { } existing) return existing;
                var created = new AbilityTrigger { Event = ev.Name, Job = job, Statuses = statuses.ToList(), Actions = actions.ToList() };
                pack.AbilityTriggers.Add(created);
                return created;
            }

            var row = new ChipRow();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(job);
            row.Continue();

            string? removeStatus = null, removeAction = null;
            void AbilityChip(string name, bool isAction)
            {
                var known = isAction ? EventWatcher.ActionExists(name) : EventWatcher.StatusExists(name);
                var tip = known
                    ? isAction ? $"Plays the moment you use {name} (instant ones too)." : $"Plays when {name} goes up on you."
                    : $"The game has no {(isAction ? "action" : "buff")} named \"{name}\", so this never plays.";
                var popup = $"##abilchip{(isAction ? "a" : "s")}{name}";
                if (row.Chip($"{(isAction ? "uses " : "")}{name}##{(isAction ? "a" : "s")}{name}", true, tip + "\nClick to remove.",
                             !known ? Warn : isAction ? Good : Accent))
                    ImGui.OpenPopup(popup);
                if (ImGui.BeginPopup(popup))
                {
                    ImGui.TextUnformatted(isAction ? $"Uses {name}" : $"{name} goes up on you");
                    if (ImGui.SmallButton("Remove"))
                    {
                        if (isAction) removeAction = name;
                        else removeStatus = name;
                        ImGui.CloseCurrentPopup();
                    }
                    ImGui.EndPopup();
                }
            }
            foreach (var name in statuses) AbilityChip(name, false);
            foreach (var name in actions) AbilityChip(name, true);
            if (statuses.Count + actions.Count == 0)
                row.Chip("nothing: never plays##none", false, null, Warn);

            if (row.Chip("+##addabil", false, "Add a buff or an action that sets this off on " + job + "."))
            {
                abilityDraft = string.Empty;
                ImGui.OpenPopup("##addabilpop");
            }
            if (ImGui.BeginPopup("##addabilpop"))
            {
                if (ImGui.RadioButton("Uses an action", abilityDraftIsAction)) abilityDraftIsAction = true;
                ImGui.SameLine();
                if (ImGui.RadioButton("A buff goes up on you", !abilityDraftIsAction)) abilityDraftIsAction = false;
                if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
                ImGui.SetNextItemWidth(260);
                var enter = ImGui.InputTextWithHint("##abilname", abilityDraftIsAction ? "Action name, e.g. Triplecast" : "Buff name, e.g. Ley Lines",
                                                    ref abilityDraft, 64, ImGuiInputTextFlags.EnterReturnsTrue);
                var name = abilityDraft.Trim();
                var exists = abilityDraftIsAction ? EventWatcher.ActionExists(name) : EventWatcher.StatusExists(name);
                if (name.Length > 0)
                    ImGui.TextColored(exists ? Good : Warn, exists ? "Found in the game." : "Not found: check the spelling (English names).");
                if (!exists) ImGui.BeginDisabled();
                if (ImGui.Button("Add") || (enter && exists))
                {
                    var edit = Edit();
                    var list = abilityDraftIsAction ? edit.Actions : edit.Statuses;
                    if (!list.Contains(name, StringComparer.OrdinalIgnoreCase)) list.Add(name);
                    Changed();
                    ImGui.CloseCurrentPopup();
                }
                if (!exists) ImGui.EndDisabled();
                ImGui.EndPopup();
            }

            if (mine != null)
            {
                if (row.Chip("Reset##reset", false, "Go back to the built-in list for " + job + ".", Muted))
                {
                    pack.AbilityTriggers.Remove(mine);
                    Changed();
                }
            }

            if (removeStatus != null) { Edit().Statuses.Remove(removeStatus); Changed(); }
            if (removeAction != null) { Edit().Actions.Remove(removeAction); Changed(); }
            ImGui.PopID();
        }
        ImGui.TextColored(Muted, "A buff that's already up when you zone in doesn't count. Friends need Outer Voice 1.0 to hear your changes.");
        ImGui.TreePop();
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
