# Outer Voice

A Dalamud plugin that gives your FFXIV character a voice. Record lines for things that happen
in duties (raises, deaths, Kardia swaps, big heals, wipes, clears) and they play, with the text
shown as a battle-talk pop-up, chat line or toast. Share your voice pack with friends: when
you're in a party together, you hear their character too, and they hear yours.

Everything runs on your own machine. The plugin only reads what your game already shows you
(HP bars, status icons, cast bars, duty state). Nothing is sent anywhere while you play.

## Install

1. In game, open `/xlsettings` → **Experimental**.
2. Under **Custom Plugin Repositories**, paste this link, tick **Enabled**, and click **Save**:
   ```
   https://raw.githubusercontent.com/Historian-90/OuterVoice/main/repo.json
   ```
3. Open `/xlplugins`, search for **Outer Voice**, and install it.
4. Type `/ov` (or `/outervoice`) to open it.

## What's new

After an update, a **What's new** window lists what changed. Open it any time from
**Settings > About**. The full list is in [CHANGELOG.md](CHANGELOG.md).

## Finding your way around

The icons on the left switch pages: **Lines** (what your character says), **Replies** (answering
friends' lines), **Voice Pack** (folder, character, sharing), **Friends** (friends' packs), **Settings**
and **Status** (what Outer Voice sees right now, and why a line did or didn't play; **Copy snapshot**
copies it all for troubleshooting).

## Make your voice pack

1. **Voice Pack** page: click **Browse...** and pick a folder (an empty one is fine), then
   **Create a new voice pack here**. Click **Use my character** so friends' plugins know whose
   voice it is.
2. **Lines** page: search for a moment (a wipe, Kugane, rain...), click it, then **+ Add line** and
   type a line on the right. The **Plays on** chip on each line sets which jobs it plays on: **Every job**,
   a role (**Tanks**, **Healers**, **Melee**, **Ranged**, **Casters**) or any mix of jobs. Click **Add audio...** on a line to attach a recording (mp3 or wav); it's copied into
   your pack folder.
3. Click **Save** at the top when you're done. If the plugin updates or closes before you save, your
   changes are kept and the top of the window offers **Restore them** next time.
4. **Play** (top right of a moment) plays one of its lines at random. The play button at
   the start of a line plays that line. Settings > Testing plays any event.

Lines set to **Every job** play on any job. On a job that also has its own lines for an event, both
are mixed: playing SGE picks from SGE lines and Every job lines together (never another job's).
Each line has a weight (how often it's picked). The
job chips at the top of the Lines page only filter the list: **All**, **Every job**, or one
job (what plays on it: its own lines plus Every job lines). New lines go to the job you're showing,
or to Every job.

## Clean up

Recordings that no line uses build up in the pack folder (old copies left when lines move between
jobs, deleted lines...). They're never sent to friends. **Voice Pack > Clean up > Find unused files**
lists them with their total size; **Move to the Recycle Bin** removes them (and empty job folders).
Save first: it only looks at saved lines.

## Portrait

On the **Voice Pack** page, **Portrait > Choose a picture...** sets your character's picture (PNG or
JPG). With **Settings > Text pop-ups > Show text as: Battle-talk pop-up**, it appears in the game's
own pop-up, like an NPC's. **Size**, **Left / right** and **Top / bottom** frame it (each change
shows a preview pop-up). A PNG with a transparent background looks most like the game's NPC
portraits. The picture and its framing travel with your pack, so friends see it in their pop-ups.

**Settings > Text pop-ups > Box style** picks the pop-up's look: **Parchment** (the usual one),
**Frosted**, **Shadow** (see-through black) or **Classic blue**. Picking one shows a preview.

This needs **Penumbra**: Outer Voice asks Penumbra to show your picture in place of a spare game
icon while the plugin is running (nothing is installed, and it's gone when the plugin unloads).
Without Penumbra, pop-ups show without a picture.

## Share with friends

- **Voice Pack** page → **Export pack for friends...** makes one .zip (clips are compressed for
  sharing by default). Send it however you like.
- **Friends** page → **+ Add friend** → **Import a .zip file instead...** to add a friend's .zip.
  Pick a friend in the list for their mute and volume.

Friends' voices play when they're in your party.

### Sync through Dropbox or OneDrive (no more passing zips around)

This uses the **Dropbox or OneDrive desktop app** on your PC (the folder it keeps in sync, like
`C:\Users\you\OneDrive`), not the website: the plugin writes your pack into that folder and the app
uploads it for you.

- **Share yours:** Voice Pack page -> **Share through Dropbox or OneDrive** -> pick a folder inside the
  Dropbox or OneDrive folder the app syncs. Your pack's zip is kept there and re-published every
  time you save. Share **that file** (right-click it in File Explorer -> Share, "Anyone with the link"
  can view -> Copy link) and send the link to friends once.
- **Follow a friend:** Friends page -> **+ Add friend** -> paste their link -> **Subscribe**. The
  plugin checks it when you log in and every 30 minutes, and downloads only when it changed. Pick the
  friend in the list to choose automatic updates or ask first (an **Update** button appears).

Supported links: Dropbox file links, and personal OneDrive file links (1drv.ms / onedrive.live.com).

Safety: only https links on Dropbox's or OneDrive's own servers are accepted (checked on every
redirect too), downloads must be a real pack zip under 200 MB that unpacks to under 400 MB, line
text is stripped of hidden control codes, friends' clips over 30 seconds are skipped, **Tame loud
clips** limits their loudness, and a link can never switch to voicing a different character than
the one it first delivered.
Privacy: anyone with your link can download your pack, and the share page may show your account
name to people who open it in a browser. You can turn the link off at any time.

### No audio chaos

- **One voice at a time.** All voices share one audio channel and one gap between lines. Only a
  more urgent line can cut in, and it replaces what's playing instead of overlapping.
- **Personal events belong to their owner.** A raise, death, Kardia swap or big heal is only
  voiced by the character who did it.
- **Everyone hears the same line.** Each time an event plays, the line is picked at random, but in a
  way every player's machine agrees on, so you and your friends hear the very same line. The line
  picked last time for that event is skipped for the next few minutes, so a character never says the
  same line twice in a row (as long as the event has more than one line).
- **Custom events wait their turn.** A custom event only cuts off a line that's already playing when
  its **Urgent** box is ticked.
- **Quiet during scenes.** During cutscenes, NPC dialogue and loading screens (and for a few
  seconds after), no voice or text plays, anything playing stops, and nothing is saved up to play
  afterwards.
- **Shared events get one speaker.** Duty start, wipes, clears, tank deaths, clutch saves and big
  pulls are voiced by one party member, picked the same way on everyone's machine (with the same
  line), so everyone hears the same thing.

## Events

**General events**

| Event | When it fires |
|---|---|
| Duty start | A duty commences |
| Clutch save | Someone drops under 15% HP and is back above 50% within 3 seconds |
| Tank death | A tank in the party dies |
| Raise | Someone gets a Raise from you |
| You die | You die |
| Wipe | The party wipes |
| Big pull | 5+ targetable, hostile enemies in combat within 30 yalms for over a second |
| Duty complete / Clean clear | Duty cleared (clean = no deaths) |
| Limit Break 1 / 2 / 3 | You start casting a Limit Break (works without a gauge too, e.g. Explorer Mode) |

**Social** (general events)

| Event | When it fires |
|---|---|
| Joining a party | You join someone else's party (normal or cross-world) |

Only the person who joins speaks: you when you join someone's party, and a friend with a pack (in
their voice) when they join yours. Forming a party by inviting someone doesn't play your line, and
Duty Finder groups don't count.

**Treasure** (general events)

| Event | When it fires |
|---|---|
| Treasure coffer | You open a treasure coffer (dungeons, raids, and anywhere else) |
| Treasure map coffer | You open a treasure map coffer |

Only the person who opens the coffer speaks (you, or a friend with a pack when they open one).
Coffers other people open stay silent, and so do coffers that are already open when you arrive.

**Places** (general events)

You arrive in a different kind of place: City, Field, Inn, Residential area, Home, House,
Apartment, Gold Saucer or Island Sanctuary.

- **Cities** have their own lines too: Limsa Lominsa, Gridania, Ul'dah, Ishgard, Idyllshire,
  Rhalgr's Reach, Kugane, Doman Enclave, The Crystarium, Eulmore, Old Sharlayan, Radz-at-Han,
  Tuliyollal and Solution Nine. A city with no lines of its own plays the plain City line. Moving
  around inside the same city (Limsa's Upper to Lower Decks) is silent.
- **Home** is your own house, FC house, private chambers or apartment (found automatically), or any
  place you register as home under **Settings > Homes**. Anyone else's house plays House or
  Apartment ("Pardon the intrusion"). With no Home lines, your House/Apartment lines play.
- **Friends** play their arrival lines when they arrive where you are and you can see them. If you
  arrive together, one of you speaks. A registered home with **Friends live here** ticked plays a
  friend's Home line instead of House.
- The first zone after logging in doesn't count.

**Homes** (Settings): go inside a house or apartment and click **Register this place**. Rename it,
tick **Home** (your Home line plays there) and **Friends live here** (friends' Home lines too).
Registered places can also be picked in a custom event's **Place** condition.

**State** (general events)

You (or a friend near you) start Swimming, Diving, Mounted, Flying, Crafting, Gathering, Fishing,
Performing, or draw your weapon outside combat. Nothing plays in duties or combat, or for something
already going on after a loading screen. Friends' Diving, Flying and Fishing can't be seen from your
game, so those only play for you.

**Time of day** (general events)

Eorzea time moves into a new part of the day: Dawn (5:00), Morning (7:00), Day (12:00), Dusk (17:00),
Evening (19:00), Night (22:00). One voice in the party comments, not in duties or combat. A new period
comes every 9-15 real minutes, so each has a 30-minute cooldown.

**Weather** (general events)

The weather changes while you're out in the world, or you arrive somewhere with inclement weather
(anything but clear skies and clouds). Arriving doesn't repeat: teleporting from rain to more rain
is silent, and each kind of weather plays at most once per 30 minutes on arrival. Nothing is said in
duties or combat. Everyone in the zone sees the same weather, so one voice in the
party comments.

| Event | Weather |
|---|---|
| Clear skies | Clear Skies, Fair Skies |
| Clouds | Clouds |
| Fog | Fog |
| Wind | Wind, Gales |
| Rain | Rain, Showers |
| Thunder | Thunder, Thunderstorms |
| Snow | Snow, Blizzards |
| Heat | Hot Spells, Heat Waves |
| Dust | Dust Storms, Sandstorms |
| Gloom | Gloom, umbral weather and anything stranger (Auroras, Moon Dust...) |

**Idle** (general events)

Random chatter while you're standing around. It only starts after you've stood still for a while:
moving, fighting, a duty, crafting or gathering starts the wait over (turning on the spot and emotes
don't). Under Settings > Chatter, choose how often (Off, Rare, Normal, Frequent) and how long you must
stand still first (default 5 minutes).
Friends who are idle too hear the same line from the same one voice.

**Job-specific**

| Job | Events |
|---|---|
| PLD, WAR, DRK, GNB | Tank stance on, Invulnerability (Hallowed Ground, Holmgang, Living Dead, Superbolide), Burst window |
| WHM | Big heal (Temperance, Liturgy of the Bell), Burst (Presence of Mind) |
| SCH | Big heal (Seraphism), Burst (Dissipation) |
| AST | Big heal (Neutral Sect, Macrocosmos), Burst (Divination), Card play |
| SGE | Big heal (Pneuma, Kerachole, Holos, Panhaima), Kardia swap |
| DNC | Burst (Technical Finish, Devilment), Dance partner swap |
| BRD | Burst (Battle Voice, Radiant Finale), New song |
| RPR | Burst (Arcane Circle), Enshroud |
| MNK, DRG, NIN, SAM, VPR, MCH, BLM, SMN, RDM, PCT | Burst window (each job's own big buff) |

With a job chip picked, the Lines page only shows the job abilities that job has. Open Burst window,
Big heal, Tank stance, Invulnerability, Enshroud or Song and **What sets it off** lists, per job, the
buffs and actions that play it. Change them freely: click **+** to add a buff (plays when it goes up
on you) or an action (plays the moment you use it, so instant skills like Triplecast work), click a
chip to remove it, and **Reset** goes back to the built-in list. Names are checked against the game
as you type. Your changes are saved in your pack, so friends with Outer Voice 1.0 or newer hear
them too.

For **Kardia** and **Dance partner**, a line's **Initial** chip makes it play when you first choose a
partner; **Switching** lines play when you move your partner to someone else. A stance or buff
that's already on when you zone in doesn't trigger a line.

Skill names are looked up from the game in English, so this currently assumes an English client.

## Your own moments

Click **+ New moment** at the bottom of the Lines page to make your own trigger (say, *Uses an
action: Manaward*). It opens on the right with
its conditions ready to fill in (**Edit trigger** opens them again later). Your event plays a line the moment
**all** of its conditions are true at the same time. Use **+ Or when...** to add another set of conditions:
the event then plays when **any one** set is completely true (for example *Thancred dies* **or** *Thancred
drops below 10% HP*).

Some conditions have a **Who** box: **You**, **Your target**, **Anyone in party**, or **A player...**
(type a name or pick a friend). The line is always said by your character, so *"When Thancred dies"*
can make your character say something about it. Conditions, grouped as in the dropdown:

**Actions** (yours)
- **Starts casting** an action (the moment a cast bar appears)
- **Uses an action**: the moment an action goes off, so instant skills, oGCD abilities and finished
  casts all count (e.g. `Swiftcast`, `Kerachole`)
- **Doing emote**: e.g. `wave` or `/wave`

**Status & health** (Who box)
- **Has status**: a game buff or debuff. **Given by you** in the Who box means one you put on someone
  else (a party member or your target), like Haima
- **Has Moodle**: a custom status from the Moodles plugin (needs Moodles; other people's Moodles count
  when they're synced to you)
- **HP below**: HP is under a percentage you choose
- **Dies** / **Gets raised**: the moment someone falls, or gets back up

**Moments**
- **Treasure coffer**: a coffer was just opened (yours: any, regular or treasure map; others' (Who box):
  regular coffers)
- **Joining a party**: you just joined someone's party
- **Player joins the party**: a specific player (e.g. `Thancred Waters`, world optional) joins the party
  you're in
- **Idle**: you've been standing still (out of combat and duties) for at least N minutes

**Surroundings**
- **Weather**: the current weather is of a kind (Rain, Snow, Fog...)
- **Time of day**: Eorzea time is in any of the periods you tick (Dawn, Morning, Day, Dusk, Evening, Night)
- **Place**: you're in any of the places you tick (City or a specific city, Field, Inn, Residential
  area, Home, House, Apartment, Gold Saucer, Island Sanctuary, Duty, or a registered place)
- **State**: you're doing any of the things you tick (Swimming, Diving, Mounted, Flying, Crafting,
  Gathering, Fishing, Performing, Weapon drawn, In combat). For friends' packs, Diving, Flying and
  Fishing can't be seen.

**Variants**
- **Built-in event**: makes it a *variant* (below)

### Variants

Open any built-in event and click **Make a variant**. You get your own event that starts from it
(say, *Wipe*) where you add extra conditions (a Moodle, a place, the time of day...). When the
built-in event fires and the extra conditions are true, the variant's lines play **instead of** the
built-in ones. Who speaks, cooldowns and everything else work like the built-in event. The new
variant opens straight away; it's listed next to the original with a pencil, links back to the
original ("Variant of: Wipe"), and the original lists its variants.

When a custom event and a built-in event fire for the same moment (a custom "Panhaimatinon" event
and Sage's Big heal line, say), the custom line wins.

A custom event built on **Treasure coffer** or **Joining a party** plays *instead of* the built-in
coffer or party line, so e.g. "Treasure coffer + Has Moodle *Greedy*" can replace the usual line when
that Moodle is on. Weather and idle conditions fire when they become true (not when you zone into
weather that's already there).

Lines for your events are written right under them (lines under Every job work on any job). Your
events are saved in your voice pack, so friends who import it hear them too. **Shows under** picks
where one sits in the list: **Automatic** (the topic its conditions fit), a topic, or a name of your
own (Emotes, RP, Moodles...) that becomes a folding group. Switch them **On/Off** without deleting
them.

## Replies

Once a friend's pack has downloaded, open **Replies** (the two speech bubbles). Pick the friend in the
**Show** box, find one of their lines (say, Thancred's *"Scarlet looks good on me, right?"*), press **Play**
to hear it, then **+ Add reply** and write and record your answer like any other line.

- Your reply plays **right after their line finishes**, said by your character, whenever you're nearby.
- Add several replies to the same line and one is picked each time (the same one for everyone).
- **Chance** sets how often a reply follows that line, handy for lines that come up a lot.
- Replies are saved in **your** pack, so friends who have your pack hear them too.
- If several friends replied to the same line, one of them answers. Replies don't get replies.

## Only when / except

Any moment, and any single line, can be limited with chips. Click **+** next to them and pick
**Only when...** or **Except when...**, then a kind: Job, Pose (standing, sitting, swimming), Place,
Time of day, Weather, Doing (mounted, crafting...), Has Moodle or Has status. Click a chip to change
or remove it.

- Chips on the moment ("Every line here ...") apply to all of its lines: say, Duty start *except in
  Kugane*, or Wipe *only when on healers*.
- Chips on a line apply to that line only: a rain line *only when sitting*, an idle line *except at
  night*, a burst line *only when* you have the *Inspired* Moodle.
- "Only when" chips must all be true; any true "except" chip stops the line. If no line fits, the
  moment stays quiet.

Friends on versions before 1.0 ignore the chips and hear these lines everywhere.

## Staying organized

The Lines page lists the moments you've written lines for (and the ones you made, marked with a
pencil) on the left, under five topics: **Combat** (job abilities included), **Party & social**,
**Places**, **World** (weather, time of day, swimming, crafting...) and **Idle**. Cities, housing,
weather and time of day fold away; click a group to open it. The number is how many lines a moment
has; a filled dot means they're all recorded, a hollow one means some still need audio.

The chips at the top filter the list: **All**, **Every job**, your current job, or any other job
under **Jobs...**; **No audio** (only moments with lines still waiting for
a recording) and **Unused** (lines whose moment no longer exists).

Click a moment to see its lines on the right. Each line is a single row: play, the text, and chips
for anything out of the ordinary (which jobs, a higher weight, idle poses, only when / except). Click the row to open the
full editor. With a job picked, "N more lines on other jobs" shows what the filter is hiding.

Ready-made moments you haven't written lines for are hidden, so the list stays short. Search finds
them anyway (type *rain* and click Rain), or tick **Show empty moments** to list them all greyed out.
Click one and **+ Add line** to start writing.

## Chatter

**Settings > Chatter** sets how talkative each kind of event is, for every voice you hear (yours and
friends'): Combat & duties, Social, Treasure, Places, State, Time of day, Weather, Job abilities and
Your events can each be **Off**, **Less** (three times as long between lines), **Normal** or **More**
(half as long). Idle has its own setting there: how often (Off, Rare, Normal, Frequent) and how long
you must stand still first. Variants follow the event they're based on.

## Commands

`/ov` is short for `/outervoice`. (The game already uses `/voice` to mute voices.)

- `/ov`: open the window
- `/ov on` / `/ov off`
- `/ov test <event> [job]`, e.g. `/ov test raise SGE`
- `/ov reload`: re-read your pack after editing files by hand

## Lip sync

While a line plays, the speaking character's mouth moves using the game's own talking animation
(the one NPCs use in dialogue). It only affects the mouth, so whatever the body is doing keeps
going. It's visual and local: friends who have your pack see your character talk on their screen.
Turn it off on the Settings page if you prefer.

## Volume

Voices play through Windows directly rather than through the game's sound channels. By default
they follow the game's **Master** and **Voice** volume (and go silent when either is muted); turn
that off on the Settings page if you'd rather control them separately. They also follow the game's
**"Play sound when window is not active"** setting (System Configuration > Sound): if the game goes quiet
when you alt-tab away, so do the voices. The plugin's own Volume
slider and per-friend volumes apply on top.

While a line plays, the game's music and sound effects fade down a little so quiet lines are easy to
hear (Settings > Playback; you choose how far, or turn it off).

**Turn off in PvP** (Settings > Playback, on by default) keeps everyone quiet in Frontline,
Crystalline Conflict, Rival Wings and the Wolves' Den.
