using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Statuses;
using Dalamud.Game.DutyState;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace OuterVoice;

/// <summary>
/// Watches game state (read-only) and turns it into events for the Speaker, for you AND for
/// party members whose voice packs you've imported. Nothing is sent anywhere: every player's
/// plugin sees the same HP bars, statuses and cast bars, and works out the same result.
///
/// Personal events (a raise, a death, a Kardia swap, a big heal) are spoken by the character
/// who did them. Shared events (duty start, wipe, clear, tank death, clutch save, big pull)
/// are spoken by ONE voiced party member, chosen the same way on every player's machine.
/// </summary>
public sealed class EventWatcher : IDisposable
{
    private const float ClutchLow = 0.15f;
    private const float ClutchHigh = 0.50f;
    private static readonly TimeSpan ClutchWindow = TimeSpan.FromSeconds(3);
    private const int BigPullCount = 5;
    private const float BigPullRange = 30f;
    private static readonly TimeSpan BigPullHold = TimeSpan.FromSeconds(1.5);

    private readonly Speaker speaker;
    private readonly HashSet<uint> raiseIds;
    private readonly Dictionary<uint, int> limitBreakLevels;

    // LB1 and LB2 are shared by each role; every other Limit Break is a job's own LB3.
    private static readonly string[] LimitBreak1Names = ["Shield Wall", "Healing Wind", "Braver", "Big Shot", "Skyshard"];
    private static readonly string[] LimitBreak2Names = ["Stronghold", "Breath of the Earth", "Bladedance", "Desperado", "Starstorm"];

    // Tank Limit Breaks have no cast bar, but they put a buff of the same name on the tank.
    private static readonly string[] TankLimitBreakNames =
        ["Shield Wall", "Stronghold", "Last Bastion", "Land Waker", "Dark Force", "Gunmetal Soul"];

    private readonly Dictionary<uint, int> tankLimitBreakStatusLevels;
    private readonly HashSet<(uint Caster, uint Status)> tankLimitBreakSeen = new();

    /// <summary>Job triggers with their status/action names resolved to game IDs.</summary>
    private readonly List<(JobTrigger Def, HashSet<uint> Statuses, HashSet<uint> Casts)> triggers = new();

    private DateTime nextTick = DateTime.MinValue;
    private int deathsThisDuty;
    private bool wasBigPull;
    private DateTime? bigPullSince;

    // Per-entity memory, so each event fires once on the moment it happens.
    private readonly Dictionary<uint, uint> lastHp = new();
    private readonly Dictionary<uint, DateTime> lowHpSince = new();
    private readonly HashSet<(uint Caster, uint Target)> raisesSeen = new();
    /// <summary>Party members we watched fall (HP to 0) and who haven't got back up yet.</summary>
    private readonly HashSet<uint> deadSeen = new();
    private readonly Dictionary<(uint Caster, string Event), uint> partnerHolder = new();
    private readonly HashSet<(uint Caster, string Event)> partnersSeen = new();

    /// <summary>Partner buffs that just ended: who had it, and when (see PartnerSwitchWindow).</summary>
    private readonly Dictionary<(uint Caster, string Event), (uint Holder, DateTime At)> partnerDropped = new();
    private static readonly TimeSpan PartnerSwitchWindow = TimeSpan.FromSeconds(60);
    private readonly HashSet<(uint Caster, uint Target, uint Status)> givenSeen = new();
    private readonly HashSet<(uint Caster, uint Status)> selfSeen = new();
    private readonly HashSet<(uint Caster, string Event)> casting = new();

    // Characters we've seen at least once since they appeared. On first sight we only record their
    // current statuses (a tank stance that's already on shouldn't trigger a line at zone-in).
    private readonly HashSet<uint> baselined = new();

    // When each character was first seen. Moodles from sync plugins arrive a few seconds after a
    // character appears, so Moodle-based custom events wait out this grace period before they can
    // fire (otherwise a permanent Moodle would "appear" on every zone-in on friends' screens).
    private readonly Dictionary<uint, DateTime> firstSeen = new();
    private static readonly TimeSpan MoodleGrace = TimeSpan.FromSeconds(15);

    /// <summary>
    /// True during cutscenes, NPC dialogue and loading screens, and for a few seconds after.
    /// The Speaker refuses every line (voice and text) while this is set.
    /// </summary>
    public static bool Suppressed { get; private set; }

    /// <summary>Live state for the Status page (updated every tick).</summary>
    public sealed class LiveStatus
    {
        public string State = "Starting up";
        public bool Busy;
        public TimeSpan StillFor;
        public WorldState.Pose Pose;
        public List<string> Voices = new();
        public string IdleResult = "No idle check yet.";
        public DateTime IdleCheckedAt;
        public int PendingDutyLines;
        public string? PendingReply;
    }

    public LiveStatus Status { get; } = new();

    private DateTime suppressedUntil;
    private static readonly TimeSpan SceneGrace = TimeSpan.FromSeconds(3);

    private static bool InScene() =>
        Plugin.Condition[ConditionFlag.OccupiedInCutSceneEvent] ||
        Plugin.Condition[ConditionFlag.WatchingCutscene] ||
        Plugin.Condition[ConditionFlag.WatchingCutscene78] ||
        Plugin.Condition[ConditionFlag.OccupiedInQuestEvent] ||
        Plugin.Condition[ConditionFlag.BetweenAreas] ||
        Plugin.Condition[ConditionFlag.BetweenAreas51];

    /// <summary>A party member (or you) who has a voice pack.</summary>
    private sealed record Actor(uint EntityId, string CharacterId, string Job, VoicePack Pack, IBattleChara? Obj);

    /// <param name="Present">In your zone and loaded near you. Party members elsewhere still show in the
/// party list, but their HP and statuses there can't be trusted.</param>
    private sealed record Member(uint EntityId, uint Hp, uint MaxHp, bool IsTank, StatusList? Statuses, bool Present);

    public EventWatcher(Speaker speaker)
    {
        this.speaker = speaker;
        raiseIds = StatusIdsNamed("Raise");

        // Every Limit Break action in the game (action category 9 = "Limit Break"), with its level
        // worked out from the action itself, so it works without a gauge (e.g. Explorer Mode).
        limitBreakLevels = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()
            .Where(r => r.ActionCategory.RowId == 9)
            .ToDictionary(r => r.RowId, r => LimitBreakLevelOf(r.Name.ExtractText()));

        tankLimitBreakStatusLevels = Plugin.DataManager.GetExcelSheet<Status>()
            .Where(r => TankLimitBreakNames.Contains(r.Name.ExtractText(), StringComparer.OrdinalIgnoreCase))
            .ToDictionary(r => r.RowId, r => LimitBreakLevelOf(r.Name.ExtractText()));
        if (tankLimitBreakStatusLevels.Count == 0)
            Plugin.Log.Info("No tank Limit Break buffs found in game data; tank LBs won't trigger.");
        foreach (var t in JobTriggers.All)
        {
            var statuses = StatusIdsNamed(t.Statuses);
            var casts = ActionIdsNamed(t.Casts ?? []);
            var missing = t.Statuses.Where(n => !StatusIdsNamed(n).Any())
                                    .Concat((t.Casts ?? []).Where(n => !ActionIdsNamed(n).Any()))
                                    .ToList();
            if (missing.Count > 0)
                Plugin.Log.Info($"{t.Job} {t.Event}: no game data named {string.Join(", ", missing)}; that part won't trigger.");
            triggers.Add((t, statuses, casts));
        }

        Plugin.Framework.Update += OnUpdate;
        speaker.LineSpoken += OnLineSpoken;
        Plugin.DutyState.DutyStarted += OnDutyStarted;
        Plugin.DutyState.DutyWiped += OnDutyWiped;
        Plugin.DutyState.DutyCompleted += OnDutyCompleted;
    }

    public void Dispose()
    {
        Plugin.Framework.Update -= OnUpdate;
        speaker.LineSpoken -= OnLineSpoken;
        Plugin.DutyState.DutyStarted -= OnDutyStarted;
        Plugin.DutyState.DutyWiped -= OnDutyWiped;
        Plugin.DutyState.DutyCompleted -= OnDutyCompleted;
    }

    /// <summary>Your current job's abbreviation ("SGE", "WHM", ...), or null when not logged in.</summary>
    public static string? CurrentJob()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        return me == null ? null : JobAbbrev(me.ClassJob.RowId);
    }

    // ---- Duty events (the same moment for everyone in the duty) -------------------

    private void OnDutyStarted(IDutyStateEventArgs args)
    {
        deathsThisDuty = 0;
        // "Duty commenced" comes right after the loading screen, inside the quiet period that
        // follows it (and before the party has loaded in), so wait a moment instead of speaking now.
        QueueShared("duty_start", TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(25));
    }

    private void OnDutyWiped(IDutyStateEventArgs args) =>
        QueueShared("wipe", TimeSpan.Zero, TimeSpan.FromSeconds(15));

    private void OnDutyCompleted(IDutyStateEventArgs args) =>
        QueueShared(deathsThisDuty == 0 ? "duty_complete_clean" : "duty_complete", TimeSpan.Zero, TimeSpan.FromSeconds(15));

    /// <summary>Duty moments waiting to be said: what, not before when, and until when to keep trying.</summary>
    private readonly List<(string Event, DateTime NotBefore, DateTime Until, uint Territory)> pendingShared = new();
    private DateTime nextSharedRetry;

    private void QueueShared(string eventName, TimeSpan delay, TimeSpan window)
    {
        var now = DateTime.UtcNow;
        pendingShared.RemoveAll(p => p.Event == eventName);
        pendingShared.Add((eventName, now + delay, now + delay + window, Plugin.ClientState.TerritoryType));
    }

    /// <summary>
    /// Says queued duty moments once nothing (cutscene, loading screen, another line) is in the way.
    /// Called every tick outside scenes.
    /// </summary>
    private void FlushPendingShared(DateTime now)
    {
        if (pendingShared.Count == 0 || Suppressed || now < nextSharedRetry) return;
        nextSharedRetry = now + TimeSpan.FromSeconds(0.5);
        for (var i = pendingShared.Count - 1; i >= 0; i--)
        {
            var p = pendingShared[i];
            // Left the duty (or zoned) before it could be said: it belongs to that place, drop it.
            if (Plugin.ClientState.TerritoryType != p.Territory)
            {
                pendingShared.RemoveAt(i);
                continue;
            }
            if (now < p.NotBefore) continue;
            if (SayShared(p.Event, partyOnly: true))
            {
                pendingShared.RemoveAt(i);
            }
            else if (now >= p.Until)
            {
                pendingShared.RemoveAt(i);
                Plugin.Log.Warning($"{p.Event}: nothing played ({speaker.LastDrop ?? "nobody nearby has lines for it"})");
            }
        }
    }

    // ---- Polling ----------------------------------------------------------------------

    private void OnUpdate(IFramework framework)
    {
        var now = DateTime.UtcNow;
        if (now < nextTick) return;
        nextTick = now.AddMilliseconds(150);

        // Cutscenes, NPC dialogue and loading screens: stay silent, and stop anything playing.
        if (InScene())
        {
            if (!Suppressed)
            {
                Suppressed = true;
                speaker.Silence();
            }
            suppressedUntil = now + SceneGrace;
            partySettleUntil = now + PartySettle;
            // Forget what we'd seen, so changes that happened during the scene aren't treated as
            // new events afterwards (no backlog of lines when it ends).
            ResetTransientState();
            Status.State = "In a cutscene, NPC dialogue or loading screen (nothing plays)";
            return;
        }
        if (Suppressed && now >= suppressedUntil)
            Suppressed = false;

        var busy = Plugin.Condition[ConditionFlag.InCombat] || InDuty();
        if (busy || !StandingStill()) lastBusy = now;

        var me = Plugin.ObjectTable.LocalPlayer;
        pendingLines.Clear();
        currentWeatherLabel = CurrentWeatherLabel();
        currentPeriod = WorldState.CurrentPeriod().Label;
        currentPlace = WorldState.CurrentPlace();
        CheckParty(now, me);
        var actors = me == null ? new List<Actor>() : Actors(me);
        Status.Busy = busy;
        Status.StillFor = now - lastBusy;
        Status.Pose = WorldState.PoseOf(me);
        Status.Voices = actors.Select(a => $"{speaker.DisplayName(a.Pack)} ({a.CharacterId}) on {a.Job}").ToList();
        Status.PendingDutyLines = pendingShared.Count;
        Status.PendingReply = pendingReply is { } pr ? $"{pr.Replier}, due {Math.Max(0, (pr.Due - now).TotalSeconds):0.0} s" : null;
        Status.State = me == null ? "Not logged in"
            : actors.Count == 0 ? $"No voices here: your pack has no lines for {JobAbbrev(me.ClassJob.RowId) ?? "this job"} " +
                                  "(and no Every job lines), and no friends with packs are nearby"
            : Suppressed ? "Just after a cutscene or loading screen (quiet for a moment)"
            : "Running";
        if (me == null || actors.Count == 0)
        {
            ResetTransientState();
            if (me == null) placeTerritory = 0; // logged out: the next zone is a fresh start
            return;
        }

        var members = Members(me).ToList();
        currentMembers = members;
        var byId = actors.ToDictionary(a => a.EntityId);
        currentActors = actors;
        FlushPendingShared(now);
        FlushReply(now);

        partnersSeen.Clear();
        foreach (var m in members)
        {
            if (m.MaxHp == 0) continue;

            if (!m.Present)
            {
                // Away (another zone, or not loaded yet): forget their HP so coming back isn't read
                // as a death or a recovery, and keep a partner buff they hold from counting as dropped.
                lastHp.Remove(m.EntityId);
                deadSeen.Remove(m.EntityId);
                foreach (var key in partnerHolder.Where(kv => kv.Value == m.EntityId).Select(kv => kv.Key).ToList())
                    partnersSeen.Add(key);
                continue;
            }

            // Deaths: the dead character voices their own death; tank deaths are a shared event.
            var prevHp = lastHp.TryGetValue(m.EntityId, out var p) ? p : m.Hp;
            if (prevHp > 0 && m.Hp == 0)
            {
                deathsThisDuty++;
                if (byId.TryGetValue(m.EntityId, out var dead))
                    Say(dead, "self_death");
                else if (m.IsTank)
                    SayShared("tank_death", partyOnly: true);
            }
            if (prevHp > 0 && m.Hp == 0) deadSeen.Add(m.EntityId);
            else if (m.Hp > 0) deadSeen.Remove(m.EntityId);
            lastHp[m.EntityId] = m.Hp;

            // Clutch save: dipped under 15% and came back above 50% within 3s.
            var frac = (float)m.Hp / m.MaxHp;
            if (m.Hp > 0 && frac < ClutchLow)
            {
                lowHpSince.TryAdd(m.EntityId, now);
            }
            else if (lowHpSince.TryGetValue(m.EntityId, out var since))
            {
                if (m.Hp > 0 && frac > ClutchHigh && now - since <= ClutchWindow)
                    SayShared("clutch_save", healersOnly: true, partyOnly: true);
                if (m.Hp == 0 || frac > ClutchHigh || now - since > ClutchWindow)
                    lowHpSince.Remove(m.EntityId);
            }

            if (m.Statuses == null) continue;

            foreach (var s in m.Statuses)
            {
                if (s.SourceId == 0 || !byId.TryGetValue(s.SourceId, out var caster)) continue;

                // Raise: someone gets a Raise from a voiced character.
                // Only for someone we actually saw fall: a newcomer or a party member coming back
                // into range can carry a status that looks like a Raise without having died here.
                if (raiseIds.Contains(s.StatusId) && raisesSeen.Add((caster.EntityId, m.EntityId)) &&
                    m.Hp == 0 && deadSeen.Contains(m.EntityId))
                    Say(caster, "raise");

                foreach (var (def, ids, _) in triggers)
                {
                    if (def.Job != caster.Job || !ids.Contains(s.StatusId)) continue;
                    var speak = baselined.Contains(caster.EntityId);

                    if (def.Kind == TriggerKind.PartnerSwap)
                    {
                        // Partner chosen for the first time, or moved to someone else (Kardia, Dance Partner).
                        var key = (caster.EntityId, def.Event);
                        partnersSeen.Add(key);
                        if (!partnerHolder.TryGetValue(key, out var holder))
                        {
                            // Dancers end Closed Position before picking someone new, so the buff is
                            // briefly on nobody. A pick soon after counts as a switch (or as nothing,
                            // if it's the same partner again), not as a first pick.
                            if (partnerDropped.TryGetValue(key, out var dropped) && now - dropped.At <= PartnerSwitchWindow)
                            {
                                if (dropped.Holder != m.EntityId && speak) Say(caster, def.Event, initial: false);
                            }
                            else if (speak)
                            {
                                Say(caster, def.Event, initial: true);
                            }
                            partnerDropped.Remove(key);
                        }
                        else if (holder != m.EntityId && speak)
                        {
                            Say(caster, def.Event, initial: false);
                        }
                        partnerHolder[key] = m.EntityId;
                    }
                    else if (def.Kind == TriggerKind.GiveStatus)
                    {
                        if (givenSeen.Add((caster.EntityId, m.EntityId, s.StatusId)) && speak)
                            Say(caster, def.Event);
                    }
                }
            }

            // Forget raises that have been accepted/expired so the next one fires again.
            raisesSeen.RemoveWhere(r => r.Target == m.EntityId &&
                                        !m.Statuses.Any(s => raiseIds.Contains(s.StatusId) && s.SourceId == r.Caster));
            givenSeen.RemoveWhere(g => g.Target == m.EntityId &&
                                       !m.Statuses.Any(s => s.StatusId == g.Status && s.SourceId == g.Caster));
        }

        // A partner buff that's gone from everyone was dropped; the next one counts as a first pick.
        foreach (var key in partnerHolder.Keys.Where(k => !partnersSeen.Contains(k)).ToList())
        {
            partnerDropped[key] = (partnerHolder[key], now);
            partnerHolder.Remove(key);
        }

        var watched = TrackLives(actors, now);
        CheckChests(actors, now);
        NoteActionsUsed(watched, now);

        foreach (var actor in actors)
        {
            TrackStillness(actor, now, busy);
            CheckCustomEvents(actor);
            CheckLimitBreak(actor);
            CheckSelfTriggers(actor);
            if (baselined.Add(actor.EntityId))
                firstSeen[actor.EntityId] = DateTime.UtcNow;
        }

        CheckBigPull(me);
        FlushPendingLines();
        CheckWeather(now, busy);
        CheckTimeOfDay(busy);
        var meActor = actors.FirstOrDefault(a => a.EntityId == me.EntityId);
        CheckArrivals(now, me, meActor, actors);
        CheckStates(meActor, me, busy);
        CheckFriendStates(actors, me, busy);
        CheckIdle(now, busy, actors);
    }

    // ---- Joining a party ------------------------------------------------------------------

    private sealed record PartyMember(string CharacterId, string? Job, uint EntityId);
    private sealed record PartySnapshot(Dictionary<string, PartyMember> Others, bool IAmLeader)
    {
        public bool Same(PartySnapshot o) =>
            IAmLeader == o.IAmLeader && Others.Count == o.Others.Count && Others.Keys.All(o.Others.ContainsKey);
    }

    private PartySnapshot? partyCommitted;
    private PartySnapshot? partyPending;
    private DateTime partyPendingSince;
    private static readonly TimeSpan PartyHold = TimeSpan.FromSeconds(2);
    private DateTime partySettleUntil;
    private static readonly TimeSpan PartySettle = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Someone joins a party, and the joiner says the line: you, when you join someone else's
    /// party; a friend with a voice pack, when they join yours (or the one you're in). Each player's
    /// plugin sees the same change, so everyone hears the joiner once. Duties are ignored (Duty
    /// Finder fills the party), and the party is frozen while you're in one, so coming back out
    /// to the party you queued with isn't a "join". A change must hold for 2 seconds to count.
    /// </summary>
    private void CheckParty(DateTime now, IPlayerCharacter? me)
    {
        if (me == null)
        {
            partyCommitted = partyPending = null;
            partySettleUntil = now + PartySettle;
            return;
        }
        if (InDuty()) return;

        var snap = ReadParty(me);
        if (partyCommitted == null || now < partySettleUntil)
        {
            // Just logged in or came out of a loading screen: the party list can fill in a few
            // seconds late, so only record it for now.
            partyCommitted = snap;
            partyPending = null;
            return;
        }
        if (partyPending == null || !partyPending.Same(snap))
        {
            partyPending = snap;
            partyPendingSince = now;
            return;
        }
        if (now - partyPendingSince < PartyHold || partyCommitted.Same(snap)) return;

        var before = partyCommitted;
        partyCommitted = snap;
        NotePlayerJoins(me, before, snap);

        // You joined someone's party: you weren't in one, and you're not the leader of this one.
        if (before.Others.Count == 0 && snap.Others.Count > 0 && !snap.IAmLeader)
        {
            var myJob = JobAbbrev(me.ClassJob.RowId);
            if (speaker.Pack is { } mine && myJob != null && speaker.SpeaksOn(mine, myJob))
                Moment(new Actor(me.EntityId, Plugin.CurrentCharacterId() ?? "me", myJob, mine, me), "party_join", MomentJoin);
            return; // everyone else was already there
        }

        // Friends who joined the party you're in (or formed with you as leader).
        if (!Plugin.Instance.Configuration.HearFriends) return;
        foreach (var (id, m) in snap.Others)
        {
            if (before.Others.ContainsKey(id) || m.Job == null) continue;
            if (speaker.FriendPack(id) is not { } pack || !speaker.SpeaksOn(pack, m.Job)) continue;
            var obj = Plugin.ObjectTable.FirstOrDefault(o => o.EntityId == m.EntityId && m.EntityId != 0) as IBattleChara;
            Moment(new Actor(m.EntityId, id, m.Job, pack, obj), "party_join", MomentJoin);
        }
    }

    /// <summary>Everyone else in your party (normal or cross-world), and whether you lead it.</summary>
    private static unsafe PartySnapshot ReadParty(IPlayerCharacter me)
    {
        var others = new Dictionary<string, PartyMember>(StringComparer.OrdinalIgnoreCase);
        var leader = false;

        if (Plugin.PartyList.Length > 0)
        {
            for (var i = 0; i < Plugin.PartyList.Length; i++)
            {
                var m = Plugin.PartyList[i];
                if (m == null) continue;
                if (m.EntityId == me.EntityId)
                {
                    leader = Plugin.PartyList.PartyLeaderIndex == i;
                    continue;
                }
                var world = m.World.ValueNullable?.Name.ExtractText();
                var id = string.IsNullOrEmpty(world) ? m.Name.TextValue : $"{m.Name.TextValue}@{world}";
                others[id] = new PartyMember(id, JobAbbrev(m.ClassJob.RowId), m.EntityId);
            }
        }
        else if (FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCrossRealm.IsCrossRealmParty())
        {
            // Cross-world parties (Party Finder) out in the world aren't in the normal party list.
            var proxy = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCrossRealm.Instance();
            if (proxy != null)
            {
                leader = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCrossRealm.IsLocalPlayerPartyLeader();
                var group = proxy->LocalPlayerGroupIndex;
                var count = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCrossRealm.GetGroupMemberCount(group);
                for (uint i = 0; i < count; i++)
                {
                    var m = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCrossRealm.GetGroupMember(i, group);
                    if (m == null || m->EntityId == me.EntityId) continue;
                    var name = m->NameString;
                    if (string.IsNullOrEmpty(name) || name == me.Name.TextValue && m->EntityId == 0) continue;
                    var world = Plugin.DataManager.GetExcelSheet<World>().GetRowOrDefault((uint)m->HomeWorld)?.Name.ExtractText();
                    var id = string.IsNullOrEmpty(world) ? name : $"{name}@{world}";
                    others[id] = new PartyMember(id, JobAbbrev(m->ClassJobId), m->EntityId);
                }
            }
        }

        return new PartySnapshot(others, leader);
    }

    // ---- Moments (things that just happened) for custom events -------------------------------

    private const string MomentCoffer = "coffer";
    private const string MomentCofferMap = "coffer_map";
    private const string MomentJoin = "join";
    private static readonly TimeSpan MomentWindow = TimeSpan.FromSeconds(3);

    /// <summary>When each character last opened a coffer / joined a party.</summary>
    private readonly Dictionary<(uint Entity, string Kind), DateTime> moments = new();

    /// <summary>
    /// Built-in lines for moments, held until the end of the tick so a custom event using the same
    /// moment (say, "opens a coffer" + a Moodle) can speak instead of the generic line.
    /// </summary>
    private readonly List<(Actor Actor, string Event, string Kind)> pendingLines = new();

    private void Moment(Actor actor, string eventName, string kind)
    {
        moments[(actor.EntityId, kind)] = DateTime.UtcNow;
        pendingLines.Add((actor, eventName, kind));
    }

    private bool Recent(Actor actor, string kind) =>
        moments.TryGetValue((actor.EntityId, kind), out var at) && DateTime.UtcNow - at <= MomentWindow;

    private static string ActionMoment(string actionName) => "act:" + actionName.Trim().TrimStart('/').ToLowerInvariant();
    private static string JoinedMoment(string player) => "joined:" + player.Trim().ToLowerInvariant();

    /// <summary>Records actions that just went off (instant or cast) for "Uses an action".</summary>
    private void NoteActionsUsed(HashSet<uint> watch, DateTime now)
    {
        var watcher = Plugin.Instance.Actions;
        if (!watcher.Working) return;
        if (!watcher.Watching.SetEquals(watch))
            watcher.Watching = watch;
        foreach (var (caster, actionId) in watcher.Drain())
        {
            if (!watch.Contains(caster)) continue;
            var name = ActionName(actionId);
            if (name.Length > 0) moments[(caster, ActionMoment(name))] = now;
        }
    }

    /// <summary>
    /// For "Player joins the party": who just joined, as seen by each voiced character here (you,
    /// and friends nearby). Joining someone else's party yourself only counts for them, not for you.
    /// </summary>
    private void NotePlayerJoins(IPlayerCharacter me, PartySnapshot before, PartySnapshot snap)
    {
        var myId = Plugin.CurrentCharacterId();
        var iJoinedTheirs = before.Others.Count == 0 && snap.Others.Count > 0 && !snap.IAmLeader;
        var newcomers = snap.Others.Keys.Where(k => !before.Others.ContainsKey(k)).ToList();
        if (newcomers.Count == 0) return;
        var now = DateTime.UtcNow;

        foreach (var a in Actors(me))
        {
            var isMe = a.EntityId == me.EntityId;
            IEnumerable<string> joined;
            if (isMe) joined = iJoinedTheirs ? [] : newcomers;
            else if (iJoinedTheirs) joined = myId != null ? [myId] : [];
            else if (newcomers.Contains(a.CharacterId, StringComparer.OrdinalIgnoreCase)) joined = []; // they're the one joining
            else joined = newcomers;

            foreach (var id in joined)
            {
                moments[(a.EntityId, JoinedMoment(id))] = now;
                var at = id.IndexOf('@');
                if (at > 0) moments[(a.EntityId, JoinedMoment(id[..at]))] = now; // name without the world
            }
        }
    }

    private void FlushPendingLines()
    {
        foreach (var (actor, ev, _) in pendingLines)
            Say(actor, ev);
        pendingLines.Clear();
    }

    private string? currentWeatherLabel;

    private static unsafe string? CurrentWeatherLabel()
    {
        var wm = FFXIVClientStructs.FFXIV.Client.Game.WeatherManager.Instance();
        if (wm == null) return null;
        var w = wm->GetCurrentWeather();
        if (w == 0) return null;
        var ev = WeatherEventFor(w);
        return ev == null ? null : KnownEvents.Get(ev)?.Label;
    }

    /// <summary>Since when each friend has been standing still out of combat (you use lastBusy).</summary>
    private readonly Dictionary<uint, (System.Numerics.Vector3 Pos, DateTime Since)> stillSince = new();

    private void TrackStillness(Actor actor, DateTime now, bool busy)
    {
        if (actor.Obj == null || actor.EntityId == Plugin.ObjectTable.LocalPlayer?.EntityId) return;
        var pos = actor.Obj.Position;
        var active = busy || actor.Obj.StatusFlags.HasFlag(StatusFlags.InCombat) ||
                     !stillSince.TryGetValue(actor.EntityId, out var prev) ||
                     System.Numerics.Vector3.Distance(prev.Pos, pos) > MoveThreshold;
        stillSince[actor.EntityId] = (pos, active ? now : stillSince[actor.EntityId].Since);
    }

    private TimeSpan StillFor(Actor actor)
    {
        var now = DateTime.UtcNow;
        if (actor.EntityId == Plugin.ObjectTable.LocalPlayer?.EntityId) return now - lastBusy;
        return stillSince.TryGetValue(actor.EntityId, out var s) ? now - s.Since : TimeSpan.Zero;
    }

    // ---- Treasure coffers ------------------------------------------------------------------

    private const float ChestReach = 8f; // yalms; you have to be next to a coffer to open it
    private static readonly TimeSpan ChestTargetMemory = TimeSpan.FromSeconds(3);

    /// <summary>Coffers we've seen, and whether each one was already open.</summary>
    private readonly Dictionary<ulong, bool> chestOpened = new();

    /// <summary>What each voiced character last had targeted, and when.</summary>
    private readonly Dictionary<uint, (ulong Target, DateTime At)> lastTarget = new();

    /// <summary>
    /// A treasure coffer opens, and whoever opened it says the line. Opening a coffer means
    /// targeting it and interacting from close by, so the opener is the voiced character (you, or
    /// a friend with a pack) who had it targeted in the last few seconds and is standing next to it.
    /// Coffers other people open stay silent. Coffers already open when they come into view are
    /// only recorded.
    /// </summary>
    private unsafe void CheckChests(List<Actor> actors, DateTime now)
    {
        foreach (var a in actors)
            if (a.Obj is { TargetObjectId: not 0 and not 0xE0000000 } o)
                lastTarget[a.EntityId] = (o.TargetObjectId, now);
        // Party members, targets and named players too, for "someone else opens a coffer".
        foreach (var c in trackedChars)
            if (c.TargetObjectId is not 0 and not 0xE0000000)
                lastTarget[c.EntityId] = (c.TargetObjectId, now);

        var seen = new HashSet<ulong>();
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj.ObjectKind != ObjectKind.Treasure) continue;
            var t = (FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure*)obj.Address;
            if (t == null) continue;

            var id = obj.GameObjectId;
            seen.Add(id);
            var open = t->State != FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure.TreasureState.Unopened ||
                       t->Flags.HasFlag(FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure.TreasureFlags.Opened);

            if (chestOpened.TryGetValue(id, out var wasOpen) && !wasOpen && open)
            {
                var opener = actors.FirstOrDefault(a =>
                    a.Obj != null &&
                    lastTarget.TryGetValue(a.EntityId, out var lt) && (lt.Target == id || (obj.EntityId != 0 && (uint)lt.Target == obj.EntityId)) && now - lt.At <= ChestTargetMemory &&
                    System.Numerics.Vector3.Distance(a.Obj.Position, obj.Position) <= ChestReach);
                var map = t->CofferKind == FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure.TreasureKind.TreasureHunt;
                if (opener != null)
                {
                    Moment(opener, map ? "chest_map" : "chest_open", map ? MomentCofferMap : MomentCoffer);
                }
                else if (!map)
                {
                    // Someone without a pack (or not voiced here) opened it: only a moment, for
                    // custom events about others ("Anyone in party" / a player opens a coffer).
                    var other = trackedChars.FirstOrDefault(c =>
                        lastTarget.TryGetValue(c.EntityId, out var lt) &&
                        (lt.Target == id || (obj.EntityId != 0 && (uint)lt.Target == obj.EntityId)) && now - lt.At <= ChestTargetMemory &&
                        System.Numerics.Vector3.Distance(c.Position, obj.Position) <= ChestReach);
                    if (other != null) moments[(other.EntityId, MomentCoffer)] = now;
                }
            }
            chestOpened[id] = open;
        }

        if (chestOpened.Count > seen.Count)
            foreach (var gone in chestOpened.Keys.Where(k => !seen.Contains(k)).ToList())
                chestOpened.Remove(gone);
    }

    // ---- Time of day, places, states ------------------------------------------------------

    private string currentPeriod = string.Empty;
    private string? currentPlace;
    private string? lastPeriod;

    /// <summary>
    /// The Eorzean time of day moves into a new period (dawn, morning...). Everyone sees the same
    /// clock, so one voice in the party comments. Not in duties or combat.
    /// </summary>
    private void CheckTimeOfDay(bool busy)
    {
        var (label, _, ev) = WorldState.CurrentPeriod();
        if (lastPeriod == null || label == lastPeriod)
        {
            lastPeriod = label;
            return;
        }
        lastPeriod = label;
        if (!busy) SayShared(ev);
    }

    private uint placeTerritory;

    /// <summary>Where you were last (place key), for "is this a different place?". Null right after login.</summary>
    private string? lastPlaceKey;
    private bool placeSeenOnce;

    /// <summary>Friends' last known zone (from the party list) and the place key they came from.</summary>
    private readonly Dictionary<uint, uint> friendTerritory = new();
    private readonly Dictionary<uint, string?> friendCameFrom = new();

    /// <summary>
    /// Arrivals close together (you and friends loading in together) are one round: when it's due,
    /// one of the arrivals speaks, picked the same way on every player's screen.
    /// </summary>
    private DateTime? arrivalDue;
    private readonly HashSet<uint> arrivals = new();

    /// <summary>
    /// Arriving in a different kind of place (city, inn, your home...). Your own arrival, and a
    /// friend's when they arrive where you are (they must be visible, so a friend across the world,
    /// or in another house in the same district, doesn't count). City to the same city is silent,
    /// and so is the first zone after logging in.
    /// </summary>
    private void CheckArrivals(DateTime now, IPlayerCharacter me, Actor? meActor, List<Actor> actors)
    {
        var territory = Plugin.ClientState.TerritoryType;
        if (territory != placeTerritory)
        {
            placeTerritory = territory;
            OpenArrival(now, me.EntityId);
        }

        // Friends: watch their zone in the party list.
        for (var i = 0; i < Plugin.PartyList.Length; i++)
        {
            var m = Plugin.PartyList[i];
            if (m == null || m.EntityId == me.EntityId || m.EntityId == 0) continue;
            var t = m.Territory.RowId;
            if (friendTerritory.TryGetValue(m.EntityId, out var was) && was != t)
            {
                friendCameFrom[m.EntityId] = WorldState.PlaceKeyOfTerritory(was);
                if (t == territory) OpenArrival(now, m.EntityId);
            }
            friendTerritory[m.EntityId] = t;
        }

        // After a loading screen or NPC talk the speaker stays quiet for a moment; wait it out
        // instead of spending the arrival on a line that would be dropped.
        if (Suppressed) return;
        RetryArrival(now);
        if (arrivalDue is not { } due || now < due) return;
        arrivalDue = null;

        var candidates = new List<(Actor Actor, string Event)>();
        foreach (var id in arrivals)
        {
            var isMe = id == me.EntityId;
            var who = isMe ? "you" : actors.FirstOrDefault(x => x.EntityId == id)?.CharacterId ?? $"party member {id}";
            var arrival = WorldState.Arrival(isMe);
            string? before;
            if (isMe)
            {
                before = lastPlaceKey;
                lastPlaceKey = arrival?.Key;
                if (!placeSeenOnce)
                {
                    placeSeenOnce = true; // the first place after logging in isn't an arrival
                    NoteArrival($"{who} in {arrival?.Key ?? "an unlisted place"} (first place after login, silent)");
                    continue;
                }
            }
            else
            {
                friendCameFrom.TryGetValue(id, out before);
            }

            if (arrival is not { } a)
            {
                NoteArrival($"{who}: {WorldState.CurrentPlace() ?? "this zone"} has no arrival lines (duty or unlisted place)");
                continue;
            }
            if (a.Key == before)
            {
                NoteArrival($"{who} in {a.Key}, same kind of place as before, silent");
                continue;
            }
            var actor = isMe ? meActor : actors.FirstOrDefault(x => x.EntityId == id && x.Obj != null);
            if (actor == null)
            {
                NoteArrival($"{who} arrived in {a.Key}, but {(isMe ? "your pack has no lines for this job" : "they aren't visible")}");
                continue;
            }
            var ev = a.Events.FirstOrDefault(e => HasLines(actor, e) || FindVariant(actor, e) != null);
            if (ev != null) candidates.Add((actor, ev));
            NoteArrival(ev != null
                ? $"{who} arrived in {a.Key} (from {before ?? "nowhere known"}), playing {ev}"
                : $"{who} arrived in {a.Key}, but there are no lines for {string.Join(" / ", a.Events)}");
        }
        arrivals.Clear();
        if (candidates.Count == 0) return;

        candidates.Sort((x, y) => string.CompareOrdinal(x.Actor.CharacterId, y.Actor.CharacterId));
        var seconds = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime();
        var pick = candidates[(int)(Fnv1a($"arrive|{candidates[0].Event}|{seconds / 10}") % (ulong)candidates.Count)];
        pendingArrival = null;
        if (!Say(pick.Actor, pick.Event))
        {
            // Something else was talking (or the pause between lines): keep trying for a little while.
            pendingArrival = (pick.Actor, pick.Event, now + ArrivalRetryFor, territory);
            NoteArrival($"{pick.Event} held back ({speaker.LastDrop ?? "unknown reason"}), will retry");
        }
    }

    /// <summary>An arrival line that couldn't play yet: who, what, until when, and in which zone.</summary>
    private (Actor Actor, string Event, DateTime Until, uint Territory)? pendingArrival;
    private static readonly TimeSpan ArrivalRetryFor = TimeSpan.FromSeconds(30);
    private DateTime nextArrivalRetry;

    private void RetryArrival(DateTime now)
    {
        if (pendingArrival is not { } p || now < nextArrivalRetry) return;
        nextArrivalRetry = now + TimeSpan.FromSeconds(1);
        if (p.Territory != Plugin.ClientState.TerritoryType)
        {
            pendingArrival = null; // moved on already
            return;
        }
        if (Say(p.Actor, p.Event))
        {
            pendingArrival = null;
            NoteArrival($"{p.Event} played on retry");
        }
        else if (now >= p.Until)
        {
            pendingArrival = null;
            NoteArrival($"{p.Event} gave up after {ArrivalRetryFor.TotalSeconds:0} s ({speaker.LastDrop ?? "unknown reason"})");
        }
    }

    private void OpenArrival(DateTime now, uint entityId)
    {
        arrivals.Add(entityId);
        arrivalDue ??= now + ZoneInDelay;
    }

    private bool HasLines(Actor actor, string eventName)
    {
        var filter = LineFilter(actor, eventName, null);
        return actor.Pack.LinesFor(actor.Job, eventName)
                    .Any(l => (!string.IsNullOrWhiteSpace(l.Text) || l.AudioPath != null) && (filter == null || filter(l)));
    }

    /// <summary>Friends' states last tick (only what's visible on your screen).</summary>
    private readonly Dictionary<uint, HashSet<string>> friendStates = new();

    /// <summary>
    /// A friend near you starts swimming, mounts up, starts crafting... their own line plays.
    /// Diving, flying and fishing can't be seen on other players. Not in duties or combat.
    /// </summary>
    private void CheckFriendStates(List<Actor> actors, IPlayerCharacter me, bool busy)
    {
        foreach (var actor in actors)
        {
            if (actor.EntityId == me.EntityId || actor.Obj == null) continue;
            var states = WorldState.CurrentStates(actor.Obj, isMe: false);
            var seen = friendStates.TryGetValue(actor.EntityId, out var before);
            friendStates[actor.EntityId] = states;
            if (!seen || busy || states.Contains("In combat")) continue;

            foreach (var (label, ev) in WorldState.States)
            {
                if (ev == null || !states.Contains(label) || before!.Contains(label)) continue;
                Say(actor, ev);
                break;
            }
        }
    }

    private HashSet<string>? previousStates;

    /// <summary>
    /// You start swimming, mount up, cast a line... Your own line only (only your client knows what
    /// you're doing), and not in duties or combat. States already true after a loading screen
    /// don't count.
    /// </summary>
    private void CheckStates(Actor? meActor, IPlayerCharacter me, bool busy)
    {
        var states = WorldState.CurrentStates(me, isMe: true);
        var before = previousStates;
        previousStates = states;
        if (before == null || busy || meActor == null) return;

        foreach (var (label, ev) in WorldState.States)
        {
            if (ev == null || !states.Contains(label) || before.Contains(label)) continue;
            Say(meActor, ev);
            break; // one at a time
        }
    }

    // ---- Weather and idle ------------------------------------------------------------------

    private static bool InDuty() => WorldState.InDuty();

    /// <summary>What the last arrival check decided, for Settings > Testing.</summary>
    public static string LastArrival { get; private set; } = "No arrivals checked yet.";

    private static void NoteArrival(string text)
    {
        LastArrival = $"{DateTime.Now:t}: {text}";
        Plugin.Log.Warning($"Arrival: {text}"); // warning level so it shows with Dalamud's default log filter
    }

    private uint weatherTerritory;
    private byte lastWeather;
    private DateTime weatherSettleUntil;
    private static readonly TimeSpan WeatherSettle = TimeSpan.FromSeconds(10);

    // Zone-in: wait out the loading screen and scene grace, then look at the weather once.
    private DateTime? zoneInCheckAt;
    private static readonly TimeSpan ZoneInDelay = TimeSpan.FromSeconds(5);

    /// <summary>The weather you were last out in (outside duties), as a weather event name.</summary>
    private string? lastWeatherGroup;

    /// <summary>When each weather event last fired from a zone-in.</summary>
    private readonly Dictionary<string, DateTime> zoneInSpoken = new();
    private static readonly TimeSpan ZoneInRepeat = TimeSpan.FromMinutes(30);

    /// <summary>Weather worth remarking on when you arrive in it. Clear skies and clouds aren't.</summary>
    private static bool IsInclement(string ev) => ev is not ("weather_clear" or "weather_clouds");

    /// <summary>
    /// Weather lines. A change while you stay in a zone plays a line (if the kind of weather changed).
    /// Arriving in a zone also plays one, but only for inclement weather, only if you weren't already
    /// out in that kind of weather (teleporting from rain to rain is silent), and at most once per
    /// 30 minutes per kind. Nothing in duties or combat. Everyone in the zone sees the same weather,
    /// so one voice comments for the party.
    /// </summary>
    private unsafe void CheckWeather(DateTime now, bool busy)
    {
        var wm = FFXIVClientStructs.FFXIV.Client.Game.WeatherManager.Instance();
        if (wm == null) return;
        var weather = wm->GetCurrentWeather();
        var territory = Plugin.ClientState.TerritoryType;
        var inDuty = InDuty();

        if (territory != weatherTerritory)
        {
            weatherTerritory = territory;
            lastWeather = weather;
            weatherSettleUntil = now + WeatherSettle;
            zoneInCheckAt = now + ZoneInDelay;
            return;
        }

        if (zoneInCheckAt is { } at && now >= at)
        {
            zoneInCheckAt = null;
            var ev = weather == 0 ? null : WeatherEventFor(weather);
            if (ev != null && !inDuty)
            {
                var already = ev == lastWeatherGroup ||
                              (zoneInSpoken.TryGetValue(ev, out var when) && now - when < ZoneInRepeat);
                if (!busy && !already && IsInclement(ev))
                {
                    zoneInSpoken[ev] = now;
                    SayShared(ev);
                }
                lastWeatherGroup = ev;
            }
        }

        if (weather == lastWeather) return;

        var before = lastWeather;
        lastWeather = weather;
        if (weather == 0) return;
        var changed = WeatherEventFor(weather);
        if (!inDuty && zoneInCheckAt == null) lastWeatherGroup = changed;
        if (busy || now < weatherSettleUntil || before == 0) return;

        // Fair Skies to Clear Skies (and the like) isn't worth a comment.
        if (changed != null && changed != WeatherEventFor(before))
            SayShared(changed);
    }

    private static string? WeatherEventFor(byte weatherId) =>
        KnownEvents.WeatherEvent(Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Weather>()
                                       .GetRowOrDefault(weatherId)?.Name.ExtractText() ?? string.Empty);

    private DateTime lastBusy = DateTime.UtcNow;
    private System.Numerics.Vector3? lastPosition;
    private const float MoveThreshold = 0.3f; // yalms; turning on the spot or emoting doesn't count

    /// <summary>
    /// True while you're standing around: not moving, not crafting or gathering. Any of those
    /// restarts the idle wait.
    /// </summary>
    private bool StandingStill()
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null)
        {
            lastPosition = null;
            return false;
        }

        var pos = me.Position;
        var moved = lastPosition is not { } prev || System.Numerics.Vector3.Distance(prev, pos) > MoveThreshold;
        lastPosition = pos;

        return !moved &&
               !Plugin.Condition[ConditionFlag.Crafting] &&
               !Plugin.Condition[ConditionFlag.Gathering] &&
               !Plugin.Condition[ConditionFlag.Jumping];
    }
    private long lastIdleMinute = -1;

    private static int IdleChance(IdleFrequency f) => f switch
    {
        IdleFrequency.Rare => 3,
        IdleFrequency.Normal => 7,
        IdleFrequency.Frequent => 15,
        _ => 0,
    };

    /// <summary>
    /// Idle lines are personal: once a server minute, each voiced character who has been standing
    /// still long enough (you, or a friend near you) rolls for an idle line. The roll uses their name
    /// and the minute, and friends' packs carry their owner's idle settings, so your screen and
    /// theirs agree on when their character speaks. At most one idle line a minute.
    /// </summary>
    private unsafe void CheckIdle(DateTime now, bool busy, List<Actor> actors)
    {
        var minute = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime() / 60;
        if (minute == lastIdleMinute) return;
        lastIdleMinute = minute;
        Status.IdleCheckedAt = DateTime.Now;
        if (busy)
        {
            Status.IdleResult = "Skipped: in combat or in a duty.";
            return;
        }

        var cfg = Plugin.Instance.Configuration;
        if (cfg.IdleFrequency == IdleFrequency.Off)
        {
            Status.IdleResult = "Skipped: idle lines are Off (Settings > Chatter).";
            return; // you've switched idle chatter off
        }
        var myId = Plugin.ObjectTable.LocalPlayer?.EntityId;
        Status.IdleResult = "Nobody here has idle lines.";

        foreach (var actor in actors.OrderBy(a => a.CharacterId, StringComparer.OrdinalIgnoreCase))
        {
            var isMe = actor.EntityId == myId;
            var freq = isMe ? cfg.IdleFrequency : actor.Pack.SharedIdleFrequency ?? cfg.IdleFrequency;
            var minutes = isMe ? cfg.IdleMinutes : actor.Pack.SharedIdleMinutes ?? cfg.IdleMinutes;
            var chance = IdleChance(freq);
            if (chance == 0) continue;
            if (!isMe && (actor.Obj == null || actor.Obj.StatusFlags.HasFlag(StatusFlags.InCombat))) continue;
            var still = StillFor(actor);
            if (still < TimeSpan.FromMinutes(Math.Max(1, minutes)))
            {
                if (isMe) Status.IdleResult = $"You've been still {still.TotalMinutes:0.0} of the {Math.Max(1, minutes)} minutes needed.";
                continue;
            }
            var roll = Fnv1a($"idle|{actor.CharacterId.ToLowerInvariant()}|{minute}") % 100;
            if (roll >= (ulong)chance)
            {
                if (isMe) Status.IdleResult = $"Rolled {roll} (needs under {chance} on {freq}): no line this minute.";
                continue;
            }
            var pose = WorldState.PoseOf(actor.Obj);
            if (pose == WorldState.Pose.Lying)
            {
                if (isMe) Status.IdleResult = "Roll succeeded, but you're lying down (nobody talks then).";
                continue;
            }
            if (Say(actor, "idle", idlePose: pose))
            {
                Status.IdleResult = $"Played an idle line for {speaker.DisplayName(actor.Pack)} ({pose}).";
                return;
            }
            if (isMe)
                Status.IdleResult = $"Roll succeeded, but nothing played: {speaker.LastDrop ?? "unknown"}" +
                                    (speaker.LastDrop == "no line to pick" ? $" (no idle lines ticked for {pose} on this job)" : "") + ".";
        }
    }

    /// <summary>A voiced character starts casting a Limit Break (level from the action's cast bar).</summary>
    private void CheckLimitBreak(Actor actor)
    {
        if (actor.Obj == null) return;

        // Tanks: the Limit Break buff appears on the tank, from the tank.
        foreach (var (statusId, tankLevel) in tankLimitBreakStatusLevels)
        {
            var has = actor.Obj.StatusList.Any(s => s.StatusId == statusId && s.SourceId == actor.EntityId);
            if (has && tankLimitBreakSeen.Add((actor.EntityId, statusId)) && baselined.Contains(actor.EntityId))
                Say(actor, $"limit_break_{tankLevel}");
            else if (!has)
                tankLimitBreakSeen.Remove((actor.EntityId, statusId));
        }

        // Everyone else: the Limit Break cast bar.
        var key = (actor.EntityId, "limit_break");
        if (!actor.Obj.IsCasting || !limitBreakLevels.TryGetValue(actor.Obj.CastActionId, out var level))
        {
            casting.Remove(key);
            return;
        }

        if (casting.Add(key) && baselined.Contains(actor.EntityId))
            Say(actor, $"limit_break_{level}");
    }


    // ---- Replies ------------------------------------------------------------------------------

    private List<Actor> currentActors = new();

    /// <summary>A reply waiting for the line it answers to finish: who, their reply event, when, until when, seed.</summary>
    private (string Replier, string Event, DateTime Due, DateTime Until, long Seed)? pendingReply;

    private static readonly TimeSpan ReplyPause = TimeSpan.FromSeconds(0.5);
    private static readonly TimeSpan TextOnlyLineTime = TimeSpan.FromSeconds(2.5);

    /// <summary>
    /// Someone just said a line: if another character here (you, or a friend nearby) has a reply to
    /// that exact line, queue it for when the line ends. One reply per line, picked the same way on
    /// every PC (by name order and the line's shared seed). Replies never get replies.
    /// </summary>
    private void OnLineSpoken(VoicePack pack, Line line, string eventName, TimeSpan length, long seed)
    {
        if (VoicePack.IsReplyEvent(eventName)) return;
        var key = VoicePack.LineKeyOf(line);
        var candidates = currentActors
            .Where(a => !a.Pack.Character.Equals(pack.Character, StringComparison.OrdinalIgnoreCase))
            .Select(a => (Actor: a, Reply: a.Pack.Replies.FirstOrDefault(r =>
                r.To.Equals(pack.Character, StringComparison.OrdinalIgnoreCase) &&
                r.Line.Equals(key, StringComparison.OrdinalIgnoreCase))))
            .Where(x => x.Reply != null && HasLines(x.Actor, x.Reply.Event) &&
                        WorldState.PoseOf(x.Actor.Obj) != WorldState.Pose.Lying)
            .OrderBy(x => x.Actor.CharacterId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (candidates.Count == 0) return;

        var pick = candidates[(int)(Fnv1a($"reply|{seed}|{key}") % (ulong)candidates.Count)];
        if (Fnv1a($"replychance|{seed}|{pick.Actor.CharacterId.ToLowerInvariant()}") % 100 >=
            (ulong)Math.Clamp(pick.Reply!.Chance, 0, 100))
            return;

        var wait = (length > TimeSpan.Zero ? length : TextOnlyLineTime) + ReplyPause;
        var now = DateTime.UtcNow;
        pendingReply = (pick.Actor.CharacterId, pick.Reply.Event, now + wait, now + wait + TimeSpan.FromSeconds(6),
                        (long)Fnv1a($"replyline|{seed}|{key}"));
    }

    private void FlushReply(DateTime now)
    {
        if (pendingReply is not { } r || now < r.Due) return;
        if (Suppressed || Plugin.Instance.Player.IsPlaying)
        {
            if (now >= r.Until) pendingReply = null; // something else took over; let it go
            return;
        }
        pendingReply = null;
        var actor = currentActors.FirstOrDefault(a => a.CharacterId.Equals(r.Replier, StringComparison.OrdinalIgnoreCase));
        if (actor == null || WorldState.PoseOf(actor.Obj) == WorldState.Pose.Lying) return;
        speaker.Trigger(actor.Pack, r.Event, actor.Job, r.Seed, speakerEntityId: actor.EntityId, isReply: true);
    }

    // ---- Custom events ------------------------------------------------------------------------

    private readonly HashSet<(uint Caster, string Event)> customActive = new();
    private readonly Dictionary<uint, string> actionNames = new();
    private readonly Dictionary<uint, string> statusNames = new();
    private readonly Dictionary<ushort, string[]> emoteNames = new();

    /// <summary>Plays a custom event's line the moment all of its conditions are true together.</summary>
    /// <summary>Whether one custom condition is true for this character right now.</summary>
    /// <summary>True when every condition of at least one block (the first, or an "or" block) is true.</summary>
    private bool BlocksTrue(Actor actor, CustomEvent ev, ref IReadOnlyList<string>? moodles)
    {
        foreach (var block in ev.Blocks)
        {
            if (block.Count == 0 || !block.All(c => c.IsComplete)) continue;
            var all = true;
            foreach (var c in block)
                if (!ConditionTrue(actor, c, ref moodles)) { all = false; break; }
            if (all) return true;
        }
        return false;
    }

    private bool ConditionTrue(Actor actor, CustomCondition c, ref IReadOnlyList<string>? moodles)
    {
        var isMe = actor.EntityId == Plugin.ObjectTable.LocalPlayer?.EntityId;
        var obj = actor.Obj;

        // About someone else (your target, the party, a named player): true if any of them matches.
        if (CustomCondition.SupportsWho(c.Type) && c.Who != ConditionWho.You)
            return SubjectsFor(actor, c).Any(sub => SubjectTrue(sub, c));
        if (c.Type is ConditionType.Dies or ConditionType.GetsRaised or ConditionType.LowHp
                   or ConditionType.InCombat or ConditionType.WeaponDrawn)
            return obj != null && SubjectTrue(obj, c);

        switch (c.Type)
        {
            case ConditionType.BuiltIn: return true; // checked by whoever is saying the built-in line
            case ConditionType.OpenCoffer:
                return c.Value switch
                {
                    CustomCondition.CofferMap => Recent(actor, MomentCofferMap),
                    CustomCondition.CofferRegular => Recent(actor, MomentCoffer),
                    _ => Recent(actor, MomentCoffer) || Recent(actor, MomentCofferMap),
                };
            case ConditionType.Weather:
                return currentWeatherLabel != null &&
                       string.Equals(currentWeatherLabel, c.Value.Trim(), StringComparison.OrdinalIgnoreCase);
            case ConditionType.Idle: return StillFor(actor) >= TimeSpan.FromMinutes(CustomCondition.IdleMinutes(c.Value));
            case ConditionType.JoinParty: return Recent(actor, MomentJoin);
            case ConditionType.UseAction: return c.Value.Length > 0 && Recent(actor, ActionMoment(c.Value));
            case ConditionType.PlayerJoins: return c.Value.Length > 0 && Recent(actor, JoinedMoment(c.Value));
            case ConditionType.TimeOfDay: return WorldState.Picks(c.Value).Contains(currentPeriod);
            case ConditionType.Place: return WorldState.Picks(c.Value).Overlaps(WorldState.CurrentPlaceLabels(isMe));
            case ConditionType.Job: return WorldState.Picks(c.Value).Contains(actor.Job);
            case ConditionType.Pose: return WorldState.Picks(c.Value).Contains(WorldState.PoseOf(obj).ToString());
        }

        if (obj == null) return false; // the rest need the character on screen
        return c.Type switch
        {
            ConditionType.Cast => obj.IsCasting && NameMatches(ActionName(obj.CastActionId), c.Value),
            ConditionType.Status => c.Scope == ConditionScope.Target
                ? GaveStatus(actor, c.Value)
                : obj.StatusList.Any(st => NameMatches(StatusName(st.StatusId), c.Value)),
            ConditionType.Emote => EmoteNamesOf(obj).Any(n => NameMatches(n, c.Value)),
            ConditionType.Moodle => (moodles ??= MoodlesIpc.TitlesOn(obj.Address)).Any(t => NameMatches(t, MoodlesIpc.Clean(c.Value))),
            ConditionType.State => WorldState.Picks(c.Value).Overlaps(WorldState.CurrentStates(obj, isMe)),
            _ => false,
        };
    }


    // ---- Conditions about other characters ----------------------------------------------------

    /// <summary>Last seen HP per character we keep an eye on (for Dies / Gets raised).</summary>
    private readonly Dictionary<uint, uint> lifeHp = new();

    /// <summary>Everyone TrackLives watched this tick (voiced characters, party, targets, named players).</summary>
    private List<IBattleChara> trackedChars = new();
    private readonly HashSet<uint> lifeSeen = new();
    private const string MomentDied = "died";
    private const string MomentRevived = "revived";

    private bool RecentFor(uint entityId, string kind) =>
        moments.TryGetValue((entityId, kind), out var at) && DateTime.UtcNow - at <= MomentWindow;

    /// <summary>The characters a condition with a Who other than You looks at, as this actor sees them.</summary>
    private IEnumerable<IBattleChara> SubjectsFor(Actor actor, CustomCondition c)
    {
        switch (c.Who)
        {
            case ConditionWho.Target:
                if (actor.Obj?.TargetObject is IBattleChara t) yield return t;
                break;
            case ConditionWho.Party:
                foreach (var m in currentMembers)
                    if (m.Present && m.EntityId != actor.EntityId && ObjectById(m.EntityId) is { } o)
                        yield return o;
                break;
            case ConditionWho.Player:
                if (FindPlayer(c.WhoName) is { } p) yield return p;
                break;
        }
    }

    private static IBattleChara? ObjectById(uint entityId) =>
        entityId == 0 ? null : Plugin.ObjectTable.FirstOrDefault(o => o.EntityId == entityId) as IBattleChara;

    /// <summary>A player on screen by "First Last" or "First Last@World" (capitals don't matter).</summary>
    private static IPlayerCharacter? FindPlayer(string who)
    {
        who = who.Trim();
        if (who.Length == 0) return null;
        var at = who.IndexOf('@');
        var name = at > 0 ? who[..at].Trim() : who;
        var world = at > 0 ? who[(at + 1)..].Trim() : null;
        foreach (var o in Plugin.ObjectTable)
        {
            if (o is not IPlayerCharacter p) continue;
            if (!string.Equals(p.Name.TextValue, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (world != null && !string.Equals(p.HomeWorld.ValueNullable?.Name.ExtractText(), world,
                                                StringComparison.OrdinalIgnoreCase)) continue;
            return p;
        }
        return null;
    }

    private bool SubjectTrue(IBattleChara sub, CustomCondition c) => c.Type switch
    {
        ConditionType.Status => sub.StatusList.Any(st => NameMatches(StatusName(st.StatusId), c.Value)),
        ConditionType.Moodle => MoodlesIpc.TitlesOn(sub.Address).Any(t => NameMatches(t, MoodlesIpc.Clean(c.Value))),
        ConditionType.OpenCoffer => RecentFor(sub.EntityId, MomentCoffer), // others: regular coffers only
        ConditionType.Dies => RecentFor(sub.EntityId, MomentDied),
        ConditionType.GetsRaised => RecentFor(sub.EntityId, MomentRevived),
        ConditionType.LowHp => sub.MaxHp > 0 && sub.CurrentHp > 0 &&
                               sub.CurrentHp * 100UL < (ulong)LowHpPercent(c.Value) * sub.MaxHp,
        ConditionType.InCombat => sub.StatusFlags.HasFlag(StatusFlags.InCombat),
        ConditionType.WeaponDrawn => sub.StatusFlags.HasFlag(StatusFlags.WeaponOut),
        _ => false,
    };

    private static int LowHpPercent(string value) => int.TryParse(value, out var p) ? Math.Clamp(p, 1, 99) : 25;

    /// <summary>
    /// Watches HP of everyone a condition could ask about (voiced characters, present party
    /// members, their targets, and players named in custom events) to spot deaths and raises.
    /// Returns those characters' ids, which is also who the action watcher listens to.
    /// </summary>
    private HashSet<uint> TrackLives(List<Actor> actors, DateTime now)
    {
        var watch = new HashSet<uint>();
        var chars = new List<IBattleChara>();
        void Add(IBattleChara? b)
        {
            if (b == null || b.EntityId == 0 || b.EntityId == 0xE0000000 || !watch.Add(b.EntityId)) return;
            chars.Add(b);
            var hp = b.CurrentHp;
            if (lifeHp.TryGetValue(b.EntityId, out var prev))
            {
                if (prev > 0 && hp == 0) moments[(b.EntityId, MomentDied)] = now;
                else if (prev == 0 && hp > 0) moments[(b.EntityId, MomentRevived)] = now;
            }
            lifeHp[b.EntityId] = hp;
        }

        foreach (var a in actors)
        {
            Add(a.Obj);
            Add(a.Obj?.TargetObject as IBattleChara);
        }
        foreach (var m in currentMembers)
            if (m.Present) Add(ObjectById(m.EntityId));
        foreach (var name in actors.SelectMany(a => a.Pack.CustomEvents).SelectMany(e => e.AllConditions)
                                   .Where(c => c.Who == ConditionWho.Player && c.WhoName.Length > 0)
                                   .Select(c => c.WhoName).Distinct(StringComparer.OrdinalIgnoreCase))
            Add(FindPlayer(name));

        // Forget anyone out of sight, so coming back isn't read as dying or getting up.
        foreach (var id in lifeHp.Keys.Where(id => !watch.Contains(id)).ToList())
            lifeHp.Remove(id);
        trackedChars = chars;
        return watch;
    }

    /// <summary>
    /// A variant of a built-in event (a custom event with a "Built-in event" condition) whose other
    /// conditions are true right now and that this character has lines for on this job.
    /// </summary>
    private CustomEvent? FindVariant(Actor actor, string builtInEvent)
    {
        IReadOnlyList<string>? moodles = null;
        foreach (var ev in actor.Pack.CustomEvents)
        {
            if (!ev.Enabled || !ev.IsUsable || ev.VariantOf != builtInEvent) continue;
            if (!HasLines(actor, ev.Id)) continue;
            var a = actor;
            if (BlocksTrue(a, ev, ref moodles)) return ev;
        }
        return null;
    }

    private void CheckCustomEvents(Actor actor)
    {
        if (actor.Obj == null || actor.Pack.CustomEvents.Count == 0)
            return;

        IReadOnlyList<string>? moodles = null; // fetched once per character per tick, only if needed
        var settled = firstSeen.TryGetValue(actor.EntityId, out var seenAt) && DateTime.UtcNow - seenAt >= MoodleGrace;

        foreach (var ev in actor.Pack.CustomEvents)
        {
            if (!ev.IsUsable || !ev.Enabled || ev.VariantOf != null) continue; // variants play from Say()

            var allTrue = BlocksTrue(actor, ev, ref moodles);

            // During the grace period the current state is still recorded (so an already-active
            // Moodle never fires later), it just doesn't speak.
            var usesMoodles = ev.AllConditions.Any(c => c.Type == ConditionType.Moodle);
            var maySpeak = baselined.Contains(actor.EntityId) && (!usesMoodles || settled);

            var key = (actor.EntityId, ev.Id);
            if (allTrue && customActive.Add(key) && maySpeak)
            {
                Say(actor, ev.Id);
                // A custom event built on a coffer or party join replaces the built-in line for it.
                foreach (var c in ev.AllConditions)
                    if (c.Type is ConditionType.OpenCoffer or ConditionType.JoinParty)
                        pendingLines.RemoveAll(p => p.Actor.EntityId == actor.EntityId &&
                                                    (c.Type == ConditionType.JoinParty) == (p.Kind == MomentJoin));
            }
            else if (!allTrue)
                customActive.Remove(key);
        }
    }

    private List<Member> currentMembers = new();

    /// <summary>
    /// The actor put this status on someone else: any party member (or Duty Support NPC), or
    /// whoever the actor has targeted. Only statuses from the actor count.
    /// </summary>
    private bool GaveStatus(Actor actor, string wanted)
    {
        bool On(StatusList? list) =>
            list != null && list.Any(st => st.SourceId == actor.EntityId && NameMatches(StatusName(st.StatusId), wanted));

        foreach (var m in currentMembers)
            if (m.EntityId != actor.EntityId && On(m.Statuses))
                return true;

        var targetId = actor.Obj?.TargetObjectId ?? 0;
        if (targetId is 0 or 0xE0000000) return false;
        var target = Plugin.ObjectTable.SearchById(targetId) as IBattleChara;
        return target != null && target.EntityId != actor.EntityId && On(target.StatusList);
    }

    private static bool NameMatches(string actual, string wanted) =>
        string.Equals(actual.Trim(), wanted.Trim().TrimStart('/'), StringComparison.OrdinalIgnoreCase);

    private string ActionName(uint id)
    {
        if (!actionNames.TryGetValue(id, out var name))
            actionNames[id] = name = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()
                                           .GetRowOrDefault(id)?.Name.ExtractText() ?? string.Empty;
        return name;
    }

    private string StatusName(uint id)
    {
        if (!statusNames.TryGetValue(id, out var name))
            statusNames[id] = name = Plugin.DataManager.GetExcelSheet<Status>()
                                           .GetRowOrDefault(id)?.Name.ExtractText() ?? string.Empty;
        return name;
    }

    /// <summary>The emote a character is doing, by name ("Wave") and command ("wave").</summary>
    private unsafe string[] EmoteNamesOf(IBattleChara obj)
    {
        var chara = (FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)obj.Address;
        if (chara == null) return [];
        var emoteId = chara->EmoteController.EmoteId;
        if (emoteId == 0) return [];

        if (!emoteNames.TryGetValue(emoteId, out var names))
        {
            var row = Plugin.DataManager.GetExcelSheet<Emote>().GetRowOrDefault(emoteId);
            var command = row?.TextCommand.ValueNullable?.Command.ExtractText().TrimStart('/') ?? string.Empty;
            emoteNames[emoteId] = names = new[] { row?.Name.ExtractText() ?? string.Empty, command }
                                          .Where(n => n.Length > 0).ToArray();
        }
        return names;
    }

    private static int LimitBreakLevelOf(string name)
    {
        if (LimitBreak1Names.Contains(name, StringComparer.OrdinalIgnoreCase)) return 1;
        if (LimitBreak2Names.Contains(name, StringComparer.OrdinalIgnoreCase)) return 2;
        return 3;
    }

    /// <summary>Self-status and cast triggers for one voiced character.</summary>
    private void CheckSelfTriggers(Actor actor)
    {
        if (actor.Obj == null) return;
        var speak = baselined.Contains(actor.EntityId);

        foreach (var (def, ids, casts) in triggers)
        {
            if (def.Job != actor.Job || def.Kind != TriggerKind.SelfStatus) continue;

            // The pack's own trigger for this ability (edited on the Lines page) replaces the built-in one.
            if (actor.Pack.AbilityTriggerFor(def.Event, actor.Job) is { } mine)
            {
                CheckOwnAbility(actor, mine, speak);
                continue;
            }

            if (casts.Count > 0)
            {
                var key = (actor.EntityId, def.Event);
                var isCasting = actor.Obj.IsCasting && casts.Contains(actor.Obj.CastActionId);
                if (isCasting && casting.Add(key) && speak)
                    Say(actor, def.Event);
                else if (!isCasting)
                    casting.Remove(key);
            }

            foreach (var statusId in ids)
            {
                var has = actor.Obj.StatusList.Any(s => s.StatusId == statusId && s.SourceId == actor.EntityId);
                if (has && selfSeen.Add((actor.EntityId, statusId)) && speak)
                    Say(actor, def.Event);
                else if (!has)
                    selfSeen.Remove((actor.EntityId, statusId));
            }
        }
    }

    /// <summary>When each "uses an action" ability trigger last fired (per character and action).</summary>
    private readonly Dictionary<(uint Entity, string Moment), DateTime> abilityActionsHandled = new();

    /// <summary>A job ability with the pack's own trigger: its buffs going up, or its actions being used.</summary>
    private void CheckOwnAbility(Actor actor, AbilityTrigger mine, bool speak)
    {
        var spoke = false;
        foreach (var name in mine.Statuses)
        {
            foreach (var statusId in CachedStatusIds(name))
            {
                var has = actor.Obj!.StatusList.Any(s => s.StatusId == statusId && s.SourceId == actor.EntityId);
                if (has && selfSeen.Add((actor.EntityId, statusId)) && speak && !spoke)
                { Say(actor, mine.Event); spoke = true; }
                else if (!has)
                    selfSeen.Remove((actor.EntityId, statusId));
            }
        }

        foreach (var name in mine.Actions)
        {
            var key = (actor.EntityId, ActionMoment(name));
            if (!moments.TryGetValue(key, out var at)) continue;
            if (abilityActionsHandled.TryGetValue(key, out var handled) && at <= handled) continue;
            abilityActionsHandled[key] = at;
            if (speak && !spoke && DateTime.UtcNow - at <= MomentWindow)
            { Say(actor, mine.Event); spoke = true; }
        }
    }

    private static readonly Dictionary<string, HashSet<uint>> statusIdCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, HashSet<uint>> actionIdCache = new(StringComparer.OrdinalIgnoreCase);

    private static HashSet<uint> CachedStatusIds(string name)
    {
        name = name.Trim();
        if (!statusIdCache.TryGetValue(name, out var ids)) statusIdCache[name] = ids = StatusIdsNamed(name);
        return ids;
    }

    private static HashSet<uint> CachedActionIds(string name)
    {
        name = name.Trim();
        if (!actionIdCache.TryGetValue(name, out var ids)) actionIdCache[name] = ids = ActionIdsNamed(name);
        return ids;
    }

    /// <summary>Whether the game has a buff/debuff with this English name (for the editor).</summary>
    public static bool StatusExists(string name) => name.Trim().Length > 0 && CachedStatusIds(name).Count > 0;

    /// <summary>Whether the game has a player action with this English name (for the editor).</summary>
    public static bool ActionExists(string name) => name.Trim().Length > 0 && CachedActionIds(name).Count > 0;

    private void CheckBigPull(IPlayerCharacter me)
    {
        if (!Plugin.Condition[ConditionFlag.InCombat])
        {
            wasBigPull = false;
            bigPullSince = null;
            return;
        }

        // Only real enemies count. Boss fights spawn many invisible helper objects for mechanics
        // (hit areas, markers, bubbles to hide in...) that the game also marks as combatants, so
        // each one must be targetable, hostile, alive, named, and actually have HP.
        var count = Plugin.ObjectTable
            .OfType<IBattleNpc>()
            .Count(n => n.BattleNpcKind == BattleNpcSubKind.Combatant
                        && n.IsTargetable
                        && !n.IsDead
                        && n.CurrentHp > 0
                        && n.MaxHp > 1
                        && (n.StatusFlags & StatusFlags.Hostile) != 0
                        && (n.StatusFlags & StatusFlags.InCombat) != 0
                        && n.Name.TextValue.Length > 0
                        && (n.Position - me.Position).Length() <= BigPullRange);

        // Require the pull to stay big for a moment, so a brief spike doesn't trigger it.
        var now = DateTime.UtcNow;
        if (count >= BigPullCount)
            bigPullSince ??= now;
        else
            bigPullSince = null;

        var big = bigPullSince.HasValue && now - bigPullSince.Value >= BigPullHold;
        if (big && !wasBigPull)
            SayShared("big_pull", partyOnly: true);
        wasBigPull = big;
    }

    // ---- Who speaks ---------------------------------------------------------------------

    private bool Say(Actor actor, string eventName, bool? initial = null, WorldState.Pose? idlePose = null)
    {
        // Lying down (in bed, /doze): that character says nothing at all.
        if (WorldState.PoseOf(actor.Obj) == WorldState.Pose.Lying)
            return false;

        // A variant of this built-in event whose conditions hold plays instead of it.
        if (!eventName.StartsWith("custom_", StringComparison.Ordinal) && FindVariant(actor, eventName) is { } variant)
            return speaker.Trigger(actor.Pack, variant.Id, actor.Job, Seed(actor.CharacterId, variant.Id),
                                   speakerEntityId: actor.EntityId, lineFilter: LineFilter(actor, variant.Id, idlePose)) != null;
        return speaker.Trigger(actor.Pack, eventName, actor.Job, Seed(actor.CharacterId, eventName), initial: initial,
                               speakerEntityId: actor.EntityId, lineFilter: LineFilter(actor, eventName, idlePose)) != null;
    }

    /// <summary>
    /// Which of a moment's lines can play for this character right now: the moment's own "plays when"
    /// and "except" chips, each line's chips, and (for idle) the pose. Null = all of them.
    /// </summary>
    private Func<Line, bool>? LineFilter(Actor actor, string eventName, WorldState.Pose? idlePose)
    {
        var rules = actor.Pack.RulesFor(eventName);
        IReadOnlyList<string>? moodles = null;
        if (!rules.IsEmpty && !RulesPass(actor, rules.When, rules.Except, ref moodles))
            return _ => false;

        var anyLineRules = actor.Pack.LinesFor(actor.Job, eventName).Any(l => l.When.Count > 0 || l.Except.Count > 0);
        if (idlePose == null && !anyLineRules) return null;
        return l =>
        {
            if (idlePose is { } pose && !l.PlaysInPose(pose)) return false;
            if (l.When.Count == 0 && l.Except.Count == 0) return true;
            IReadOnlyList<string>? m = null;
            return RulesPass(actor, l.When, l.Except, ref m);
        };
    }

    /// <summary>Every finished "plays when" chip is true, and no finished "except" chip is.</summary>
    private bool RulesPass(Actor actor, List<CustomCondition> when, List<CustomCondition> except, ref IReadOnlyList<string>? moodles)
    {
        foreach (var c in when)
            if (c.IsComplete && !ConditionTrue(actor, c, ref moodles)) return false;
        foreach (var c in except)
            if (c.IsComplete && ConditionTrue(actor, c, ref moodles)) return false;
        return true;
    }

    /// <summary>
    /// Shared events get exactly one speaker. Every player's plugin sorts the same voiced party
    /// members the same way and uses the same server-time window, so they all pick the same one.
    /// </summary>
    /// <param name="partyOnly">
    /// Party moments (duty start, wipe, clears, tank deaths...): only you and your party can be picked,
    /// not friends who just happen to be standing nearby.
    /// </param>
    private bool SayShared(string eventName, bool healersOnly = false, bool partyOnly = false)
    {
        var me = Plugin.ObjectTable.LocalPlayer;
        if (me == null) return false;

        var party = partyOnly ? Plugin.PartyList.Select(m => m.EntityId).Append(me.EntityId).ToHashSet() : null;
        var candidates = Actors(me)
            .Where(a => party == null || party.Contains(a.EntityId))
            .Where(a => HasLines(a, eventName) || FindVariant(a, eventName) != null)
            .Where(a => !healersOnly || IsHealerJob(a.Job))
            .Where(a => WorldState.PoseOf(a.Obj) != WorldState.Pose.Lying) // asleep: someone else speaks
            .OrderBy(a => a.CharacterId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (candidates.Count == 0) return false;

        var seed = Seed("shared", eventName);
        var chosen = candidates[(int)((ulong)seed % (ulong)candidates.Count)];
        return Say(chosen, eventName);
    }

    /// <summary>Same number on every player's machine for the same thing in the same 5-second window.</summary>
    private static unsafe long Seed(string who, string eventName)
    {
        var serverTime = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework.GetServerTime();
        return (long)Fnv1a($"{who.ToLowerInvariant()}|{eventName}|{serverTime / 5}");
    }

    private static ulong Fnv1a(string s)
    {
        // string.GetHashCode() differs per process, so use a fixed hash everyone agrees on.
        var hash = 14695981039346656037UL;
        foreach (var c in s)
        {
            hash ^= c;
            hash *= 1099511628211UL;
        }
        // FNV alone leaves patterns in the low bits (picks for back-to-back moments alternated or
        // cycled), so scramble it properly (SplitMix64 finalizer). Still the same on every PC.
        hash ^= hash >> 30;
        hash *= 0xBF58476D1CE4E5B9UL;
        hash ^= hash >> 27;
        hash *= 0x94D049BB133111EBUL;
        hash ^= hash >> 31;
        return hash & 0x7FFFFFFFFFFFFFFF;
    }

    /// <summary>You (with your own pack) plus party members whose packs you've imported.</summary>
    private List<Actor> Actors(IPlayerCharacter me)
    {
        var list = new List<Actor>();
        var myJob = JobAbbrev(me.ClassJob.RowId);
        if (speaker.Pack is { } mine && myJob != null && speaker.SpeaksOn(mine, myJob))
            list.Add(new Actor(me.EntityId, Plugin.CurrentCharacterId() ?? "me", myJob, mine, me));

        if (!Plugin.Instance.Configuration.HearFriends)
            return list;

        for (var i = 0; i < Plugin.PartyList.Length; i++)
        {
            var m = Plugin.PartyList[i];
            if (m == null || m.EntityId == me.EntityId) continue;

            var world = m.World.ValueNullable?.Name.ExtractText();
            var id = string.IsNullOrEmpty(world) ? m.Name.TextValue : $"{m.Name.TextValue}@{world}";
            var job = JobAbbrev(m.ClassJob.RowId);
            if (job == null || speaker.FriendPack(id) is not { } pack || !speaker.SpeaksOn(pack, job))
                continue;

            // Party members elsewhere (another zone, or out of view) can't speak here: only
            // characters actually around you do, which is also what their own screen sees.
            if (m.GameObject is not IBattleChara obj || m.Territory.RowId != Plugin.ClientState.TerritoryType)
                continue;

            list.Add(new Actor(m.EntityId, id, job, pack, obj));
        }

        // Friends standing near you count too, party or not.
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj is not IPlayerCharacter p || p.EntityId == me.EntityId || p.EntityId == 0) continue;
            if (System.Numerics.Vector3.Distance(p.Position, me.Position) > NearbyFriendRange) continue;
            if (list.Any(a => a.EntityId == p.EntityId)) continue;

            var world = p.HomeWorld.ValueNullable?.Name.ExtractText();
            if (string.IsNullOrEmpty(world)) continue;
            var id = $"{p.Name.TextValue}@{world}";
            var job = JobAbbrev(p.ClassJob.RowId);
            if (job == null || speaker.FriendPack(id) is not { } pack || !speaker.SpeaksOn(pack, job))
                continue;

            list.Add(new Actor(p.EntityId, id, job, pack, p));
        }

        return list;
    }

    /// <summary>How close a friend outside your party has to be to count (yalms).</summary>
    private const float NearbyFriendRange = 40f;

    private static IEnumerable<Member> Members(IPlayerCharacter me)
    {
        if (Plugin.PartyList.Length == 0)
        {
            yield return new Member(me.EntityId, me.CurrentHp, me.MaxHp, IsTankJob(me.ClassJob.RowId), me.StatusList, true);

            // Duty Support / Trust NPCs aren't in the party list, but they are in the object table.
            foreach (var npc in Plugin.ObjectTable.OfType<IBattleNpc>()
                                      .Where(n => n.BattleNpcKind == BattleNpcSubKind.NpcPartyMember))
                yield return new Member(npc.EntityId, npc.CurrentHp, npc.MaxHp, IsTankJob(npc.ClassJob.RowId), npc.StatusList, true);
            yield break;
        }

        for (var i = 0; i < Plugin.PartyList.Length; i++)
        {
            var m = Plugin.PartyList[i];
            if (m == null) continue;
            var obj = m.GameObject as IBattleChara;
            var present = obj != null && m.Territory.RowId == Plugin.ClientState.TerritoryType;
            yield return new Member(m.EntityId, m.CurrentHP, m.MaxHP, IsTankJob(m.ClassJob.RowId),
                                    obj?.StatusList ?? m.Statuses, present);
        }
    }

    private void ResetTransientState()
    {
        lastHp.Clear();
        lowHpSince.Clear();
        raisesSeen.Clear();
        deadSeen.Clear();
        partnerHolder.Clear();
        givenSeen.Clear();
        selfSeen.Clear();
        casting.Clear();
        tankLimitBreakSeen.Clear();
        customActive.Clear();
        chestOpened.Clear();
        moments.Clear();
        stillSince.Clear();
        lastTarget.Clear();
        baselined.Clear();
        firstSeen.Clear();
        wasBigPull = false;
        bigPullSince = null;
        zoneInCheckAt = null;
        friendStates.Clear();
        previousStates = null;
        weatherTerritory = 0; // re-record the weather instead of commenting on a change we didn't watch
    }

    // ---- Game data lookups -----------------------------------------------------------------

    private static string? JobAbbrev(uint classJobId) =>
        Plugin.DataManager.GetExcelSheet<ClassJob>().GetRowOrDefault(classJobId)?.Abbreviation.ExtractText();

    private static bool IsTankJob(uint classJobId) =>
        Plugin.DataManager.GetExcelSheet<ClassJob>().GetRowOrDefault(classJobId)?.Role == 1;

    private static bool IsHealerJob(string job) => job is "WHM" or "SCH" or "AST" or "SGE" or "CNJ";

    private static HashSet<uint> StatusIdsNamed(params string[] names) =>
        Plugin.DataManager.GetExcelSheet<Status>()
              .Where(r => names.Contains(r.Name.ExtractText(), StringComparer.OrdinalIgnoreCase))
              .Select(r => r.RowId)
              .ToHashSet();

    private static HashSet<uint> ActionIdsNamed(params string[] names) =>
        Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>()
              .Where(r => r.IsPlayerAction && names.Contains(r.Name.ExtractText(), StringComparer.OrdinalIgnoreCase))
              .Select(r => r.RowId)
              .ToHashSet();
}
