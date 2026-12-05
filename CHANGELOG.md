# Changelog

## 1.0.1
- The **+ Add a moment** list is gone (it only repeated the list behind it). **+ New moment** now
  makes your own moment straight away, for example one that plays when you use Manaward.
- To write for a ready-made moment you haven't used yet, search for it (rain, wipe, Kugane...) or tick
  **Show empty moments**. Moments with no lines show greyed out.

## 1.0.0
- **Only when / except chips.** Limit a whole moment, or a single line, to a job, pose, place, time
  of day, weather, what you're doing, a Moodle or a status, or rule any of them out. For example: a
  rain line only when sitting, or Duty start except in Kugane. They replace the job box and the idle
  pose tick boxes on each line.
- **Job abilities are editable.** Burst window, Big heal, Tank stance, Invulnerability, Enshroud and
  Song now show **What sets it off** for each job. Add or remove buffs, or add actions (instant ones
  like Triplecast work), and Reset to go back to the built-in list.
- New **Job** and **Pose** conditions for moments you make yourself.
- The job filter is shorter: All, Every job, your current job, and **Jobs...** for the rest.
- **Friends should update to 1.0.** Older versions ignore chips and edited triggers, so they'd hear
  your lines in places you ruled out, and your abilities on the built-in buffs only.

## 0.9.27
- The Lines page has a new look. Events are now **moments**, sorted into five topics: **Combat** (job
  abilities included), **Party & social**, **Places**, **World** and **Idle**. Cities, housing,
  weather and time of day fold away so long lists stay tidy.
- Moments you made sit in the topic they fit, marked with a pencil. Their **Category** box is now
  **Shows under**: Automatic, a topic, or a group name of your own.
- Filter chips replace the Show box: pick a job, or **No audio** to find lines still waiting for a
  recording. **Unused** lines moved up there too.
- One **+ Add a moment** button replaces + Add event and + New. Making your own is at the top of
  its list.
- Lines are now compact rows (play, text, and chips for jobs, weight and poses). Click one to edit it.
  With a job picked, the page tells you how many lines it's hiding on other jobs.
- Nothing about your pack changes, so friends on older versions hear everything as before.

## 0.9.26
- New **Status** page (stethoscope icon): a live look at everything that decides whether a line
  plays. It checks whether a line can play right now, where you are and your pose, how long you've
  been standing still, the result of the last idle check, who's voiced nearby, and the last line that
  did or didn't play (with the reason). **Copy snapshot** puts it all on the clipboard for
  troubleshooting.

## 0.9.25
- The text pop-up now stays on screen for as long as the line's recording plays, so longer lines no
  longer lose their pop-up halfway through. The Pop-up duration setting now applies to lines without
  audio.

## 0.9.24
- Voices now go quiet when the game isn't the active window, if the game is set not to play sound
  in the background (System Configuration > Sound, for all sound or for Voice). A line that's playing
  stops as soon as you alt-tab away.

## 0.9.23
- Fixed: a wipe (or other duty) line could play after you'd already left the duty, voiced by a friend
  who wasn't even in it. Duty lines are now dropped once you leave, and party moments (duty start,
  wipe, clears, tank deaths, clutch saves, big pulls) only pick from your own party.

## 0.9.22
- New setting **Turn off in PvP** (Settings > Playback, on by default): no lines in Frontline,
  Crystalline Conflict, Rival Wings or the Wolves' Den.

## 0.9.21
- Fixed Dancer's Dance Partner lines: ending Closed Position and picking someone new now plays a
  switch line instead of a first-pick line. Re-picking the same partner (for example after they
  died) stays quiet.

## 0.9.20
- New **Replies** page (two speech bubbles): browse a friend's lines and add your own replies. Your
  reply plays right after their line finishes, said by your character, whenever you're nearby. Several
  replies per line are picked at random, and a Chance slider sets how often one follows.
- The Lines page now uses a single speech bubble icon.
- Friends need 0.9.20 to hear your replies.

## 0.9.19
- Custom events: the Who box (react to your target, the party or a specific player) is now on
  **Has status**, **Has Moodle**, **Treasure coffer** (regular coffers), **Dies**, **Gets raised** and
  **HP below**. Starts casting, Uses an action and Doing emote are about your own character again.
- **In combat** and **Weapon drawn** are gone from the list; the **State** condition already covers
  them. Events that already use them keep working.
- The condition dropdown is grouped: Actions, Status & health, Moments, Surroundings, Variants.
- Example names in the plugin and README now use Thancred.

## 0.9.18
- Custom events: new **Who** box on many conditions (You, Your target, Anyone in party, or a specific
  player), so your character can react to others, e.g. "When Thancred dies".
- New conditions: **Dies**, **Gets raised**, **HP below**, **In combat** and **Weapon drawn**.
- **+ Or when...** adds another set of conditions; the event plays when any one set is true.
- Friends need 0.9.18 to understand events that use these.

## 0.9.17
- Fixed: custom events cut off a line that had just started (for example Triplecast over your Burst
  line) even with Urgent unticked. Now only Urgent custom events can interrupt.
  If you relied on that (a custom event meant to replace a built-in line), tick Urgent, or make it a
  variant of the built-in event instead.
- Lines no longer repeat back to back: the line picked last time for an event is skipped for the
  next few minutes, and friends still hear the same line as you.
- The random picks are properly shuffled now; before, they could fall into patterns.

## 0.9.16
- New custom event condition **Uses an action**: plays the moment an action goes off, so instant
  skills, oGCD abilities and finished casts can have lines (for you and for friends).
- New custom event condition **Player joins the party**: plays when a specific player joins the
  party you're in. Pick them from your friends or party, or type their name.
- "Casting" is now called **Starts casting**, to tell it apart from Uses an action.

## 0.9.15
- You and your friends now always hear the same line, not just the same voice. Lines can now come
  up twice in a row, so give events that happen often (bursts, idle, weather, duty start) 4 or more
  lines. Events with only a few lines show a reminder on the Lines page.

## 0.9.14
- Fixed: duty start lines were often skipped, because the duty begins right as the loading screen
  ends, while Outer Voice is still keeping quiet. They now play a couple of seconds later.
- Wipe and duty complete lines wait out a cutscene or another line instead of being dropped.

## 0.9.13
- Fixed: lying down on a couch or bed in some poses wasn't recognised, so idle lines could still play.
  Sitting and swimming are now read the same reliable way.
- Settings > Testing shows the pose the plugin sees, to help spot anything it gets wrong.

## 0.9.12
- Characters lying down (in bed, /doze) don't say anything at all, so no more idle chatter while
  you're "asleep" and away from the keyboard.
- Idle lines now have Standing / Sitting / Swimming tick boxes, so you can write lines for idling in
  a chair or floating in water. Existing idle lines count as Standing: tick Sitting or Swimming on
  any that fit those too.

## 0.9.11
- New: while a voice line plays, the game's music, sound effects, ambience, system and performance
  sounds fade down smoothly, then fade back up when the line ends, so whispers and quiet lines are
  easier to hear. On by default; turn it off or set how quiet the rest of the game gets under
  Settings > Playback.

## 0.9.10
- Fixed: the Raise line could play when someone joined the party mid-duty, or when a party member
  came back into range (for example, rejoining you after leaving an instance later). It now only
  plays for someone you actually saw fall.
- Party members who are away no longer count for deaths or HP changes until they're back near you.

## 0.9.9
- Fixed: a party member in another zone could be picked to comment on your weather, time of day
  and other shared moments. Only friends who are actually around you speak now.

## 0.9.8
- Idle lines are now personal: each character speaks when *they* have been standing still, and
  friends hear your idle lines at the same moment you do.
- Friends standing near you now count even when you're not in a party with them.
- Your idle settings travel with your shared pack. After updating, press Publish now once so
  friends get them.

## 0.9.7
- Fixed: arrival lines (Island Sanctuary, cities, homes...) could be lost right after a loading
  screen, and the plugin then treated later arrivals there as "same place" and stayed silent.
- If another line is playing when you arrive somewhere, the arrival line now waits and plays
  shortly after instead of being dropped.
- Talking to an NPC no longer counts as arriving in the zone again.
- Arrival notes now show in /xllog, including why a line didn't play.

## 0.9.6
- A "What's new" window now opens after an update, listing what changed. Open it again any time
  from Settings > About.
- Clearer sharing instructions: Dropbox and OneDrive sharing uses the folder their desktop app syncs
  on your PC, not the website.

## 0.9.5
- New: Voice Pack > Clean up finds recordings that no line uses and moves them to the Recycle Bin.
- The Jobs table on the Voice Pack page no longer lists jobs that have no lines.

## 0.9.4
- Unsaved changes are no longer lost when the plugin updates or closes: they're kept, and the window
  offers to restore them next time.
- Searching the Lines page only lists events that actually match.

## 0.9.3
- Older lines get ids that match their event (start_01 becomes duty_start_01), with recordings
  renamed to match. The previous pack file is kept as voicepack.json.before-id-tidy.

## 0.9.2
- Each line's job box is now tick boxes: Every job, a role (Tanks, Healers, Melee, Ranged, Casters)
  or any mix of jobs.

## 0.9.1
- Every job lines play on every job, mixed with a job's own lines.

## 0.9.0
- Each line picks the job it plays on (this replaces the mood box).
- The job dropdown on the Lines page is now a Show filter: All lines, Every job, or one job.

## 0.8.5
- Island Sanctuary lines play again (it was mistaken for a duty).
- Settings > Testing shows where the plugin thinks you are and what the last arrival check did.

## 0.8.0 - 0.8.4
- Portraits: your character's picture in the game's battle-talk pop-up (needs Penumbra), with size
  and position sliders. It travels with your pack.
- Box style: Parchment, Frosted, Shadow or Classic blue.
