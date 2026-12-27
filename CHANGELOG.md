# Changelog

What changed in each public release. Every GitHub release shows its own section from this file.

## [3.2.0] 2026-12-28

* **Link with the Task Board mod.** Tasks, requests, pings and calls for help from players with the mod are shown to teammates without it, as lines of text, as the game's own markers, or both. Pilots without the mod can ping a target by locking it, unlocking it and locking it again within 3 seconds. Off by default: turn on `Pings.Enabled`, then `Pings.Messages` for the lines, `Pings.Markers` for the markers, or both.
* **Server tasks to join.** The server can suggest tasks to each side, from its objectives and from what it can see of the enemy. Players with the Task Board mod find them on its TASKS page, and several can join the same one. Off by default: turn on `Pings.Enabled` and `Requests.Enabled`.
* **`/menu`.** While the link is on, each player can turn the lines and the markers off for themselves with `/menu pings|off` and `/menu markers|off`. `/menu` on its own shows what is on, and their choice is saved.
* **More choices for the in-game score.** With `Points.Enabled` on you can give ammo drops their own score (`Points.AmmoDrop`), pay drops only once they have landed (`Points.LandedOnly`) and pay sling loads (`Points.SlingLoads`). They start blank and off, so nothing changes until you set them.
* **No false deaths at a map change.** A plane that was in the air when the map changed could be counted as a death.
* **No landing bonus for a destroyed plane.** A wreck near its own base could still get it.

## [3.1.1] 2026-12-25

* **Player names come from the player's own game.** The plugin uses the name the player's game sends when they join and passes it to the bot, so a rename shows at the next join. The old name is kept with their record.
* **The bot no longer contacts steamcommunity.com either.** With 3.0.2 only the plugin had stopped.

## [3.0.2] 2026-12-24

* **The plugin no longer contacts steamcommunity.com.** It used to look a player's name up there when the game had no name for them. It now shows the bot's last known name for them, or the name their own game reports.

## [3.0.1] 2026-12-18

* **Match length per mission group in the web panel.** The Missions window now lists the match length for each mission group and can add, change or remove one. A change to one group keeps the others.
* **Draws are recorded as draws.** A drawn match was saved in the match history as "ended early (vote)".
* **Unit pictures for 0.35.** The live map's unit pictures are rebuilt from the 0.35 game files, with the C-75 Mercator, Q-4D Hammerhead and the new HLT trucks added.
* **Coloured rank tags by default.** `Chat.TagColours` is now on by default, so rank tags show in their rank colour. Existing settings files keep what they have.

## [3.0.0] 2026-12-18

* **Built for game 0.35.** The plugin is built against the 0.35 game files. The 2.1.0 plugin does not build against them.
* **Cargo, team kill and fleet order hooks.** Updated for 0.35: unit deploy and supply drop points, team kill detection (a flood death is not a team kill) and command limits.
* **Hook check at start.** A hook whose arguments no longer fit the game is taken off and logged instead of running.
* **Inverno on the live map.** The web panel draws Inverno Highlands with its bases and grid.
* **New PvP missions in the map vote.** Cold Front, Permafrost and Supremacy.
* **New aircraft.** C-75 Mercator and Q-4D Hammerhead in the panel and the bot.
* **The game's own chat by default.** Custom chat is now off by default, and rank tags are plain by default (`Chat.TagColours`). Existing settings files keep what they have.
* **Mission pilots stay.** The pilot clean-up leaves pilots the mission placed.
* **Map vote match length.** The admin command that sets the map vote now takes the match length for a mission group.
* **Give money to a teammate.** `/give player amount` moves some of your in-game funds to someone on your team. Off by default (`Give.Enabled`).
* **Moderators.** SteamIDs under `Moderators.SteamIds` get `/modkick player reason` (kick until the next match) and `/rules` (posts your rules from `Moderators.Rules`). Nobody is a moderator until you add them.
* **The AI buys planes.** With `AiBuy.Enabled` on, the AI side buys planes with its team money and launches jets before helicopters. Off by default.
* **Plane back for a rescued pilot.** With `Points.ReturnPlane` on (and In-game score changes on), a pilot brought home puts one plane back in stock. Off by default.
* **Check your fire.** Set `Teamkill.WarnBelow` and a light friendly kill gets a private warning before it counts. Off by default.
* **Reports.** `/report` lets a player report cheating, behaviour or a server issue. It shows on the web panel's Moderation tab, and goes to a Discord webhook if you set `report.discord_webhook` in config.json.

## [2.1.0] 2026-10-31

* **Built for game 0.34.6.** The plugin is built against the 0.34.6 game files. Building it yourself now also needs `UniTask.dll` from the game's `NuclearOptionServer_Data/Managed` folder in `libs/`.
* **Commands with "/".** The plugin's and the bot's commands are now the game's own "/" commands, so they show in the game's command list as players type. "!" still works. Players on the `[Admin] SteamIds` list get the game's Admin level when they join, so only they see the admin commands. Turn it off with `Chat.SlashCommands` (needs a restart).
* **Pick a player from the list.** In admin commands, a player picked from the "/" list works the same as typing their name.
* **Vote with a plain number.** During a map vote, typing just the number (`3`) counts the same as `!3`.
* **Rank as the server tag.** Each player's rank is set as their game server tag (`Chat.RankServerTag`). Players only see it with server tags turned on in the game's chat settings. In the plugin's chat and join lines the rank now shows in its rank colour, inside brackets in the player's name colour.
* **Shorter replies.** Command replies are shorter, each line fits the chat box, `!help` separates commands with " | ", and the on screen hints show commands with "/".
* **In-game score changes.** The plugin can set the in-game score for collected and returned pilots, repairs, deploys, supply drops, spotting and jamming bonuses and base captures. It's off by default. Turn on In-game score changes (`Points.Enabled`) under Game Settings, Scoring & Ranks, and every amount can be changed there. The amounts do nothing until it's on.
* **Server test uses the new Stress Test.** The plugin's own server test now runs the Server Tester 1.1.0 Stress Test (Compasses and Vagrants with guns and heat seeking missiles, half each side), so its results compare with the Server Tester's.
* **Welcome and rank floor lines.** Players are told "NukeStats 2.1.0 is on this server" when they join, and "Rank floor raised to N" when the PvP starting rank floor goes up.
* **Plugin commands by remote command.** The plugin adds a "nukestats" remote command on the game's remote-command port (`Chat.RemoteCommand`, on by default, needs a restart). The bot sends plugin commands through it first, and uses plugin_cmd files over SFTP as before if it gets any other answer, so an older plugin still works. Turn the bot side off with `server.plugin_cmd_via_rcon` set to false in config.json. Anyone who can reach the remote-command port can run plugin commands through it, and in the standard setup the relay port is reachable from the internet; turn `Chat.RemoteCommand` off if you don't want that (see Security in the README).

## [1.9.13] 2026-10-23

* **No teamkill warnings after a match.** Once a match has ended, friendly fire while the vote for the next map is up is no longer judged, warned, punished or logged.
* **Remote commands fix.** The game answers one command per connection and then hangs up. The bot now closes the connection after each reply, so it no longer fails a send and reconnects every time.

## [1.9.12] 2026-10-20

* **Server test.** The plugin can now test your server and find the best settings for it. Start it from the Server test card in the dashboard's Settings. It waits until the server is empty and puts it back as it was.
* **Apply test results.** The dashboard can now apply the results of a server test under Game Settings.
* **Nuke fix for dense locations.** The game only tracked 4096 objects per blast. The limit has been increased. It's set with `NukeBlast.ColliderBuffer` (8192).
* **Missile fix.** Missiles that went off right after their motor burned out, the NL-98 most often, never exploded and stayed in the world until the mission ended. They now explode.
* **Results fix.** Only the first ending of a mission counts now. A Defeat ending counts as a win for the other side.
* **Fires fix.** With `Perf.SkipServerParticles` on, fires that do damage went out within seconds instead of burning for minutes. They're now left alone.
* **Memory clean-up.** The server now lets go of what each ended mission leaves behind, so it uses less memory as the day goes on.

## [1.9.3] 2026-10-13

* **Crash fix.** 1.9.2 could crash the game server when `Perf.Timing` was on. The mission timers hooked code the game
  shares between its destroy-units, capture-airbase and reach-waypoints objectives, and on the game's Mono a hook on
  shared code like that runs one objective type's version for all three. When one of those objectives started part way
  through a mission the server aborted and everyone was disconnected, which happened on my PvE server 13 times on 13
  October. The timers now only hook code that isn't shared, and the destroy-units objective check no longer hooks the
  objectives at all.
* **A guard so it can't happen again.** The plugin now refuses to put any of its hooks on that kind of shared code
  before the hook goes in, and logs an error if anything tries. If you're on 1.9.2 with `Perf.Timing` on, update to
  this one, or turn timing off and restart the server until you do.

## [1.9.2] 2026-10-13

* **The recorder is a lot lighter.** Build 3 of the
  [NOBlackBox fork](https://github.com/Tomosnuclearbombos/NOBlackBox/releases) takes about 80% less of the
  game's main thread, which on my PvE server was 54 to 85 ms of every second with 16 or more players on. It
  now hears about new units, destroyed units and explosions from the game, so it no longer searches the
  whole scene for them, and it only visits an object when its next update is due. Download the new zip and
  unzip it over the old `NOBlackBox` folder.
* **Mission objectives are checked less often.** A destroy-units objective was checking every one of its
  targets every frame, and on Escalation one objective alone cost about 10 ms of every second. The plugin
  now checks each one every quarter of a second while none of its targets are dying, and every frame again
  as soon as one is, given the game only marks one target per check. This is `Perf.DestroyCheckSeconds`
  (0.25, and 0 turns it off). On the test server it took the mission code from 11.9 to 1.5 ms a second.
* **A stuck player is let go.** Flood guard E stops the game disconnecting everyone when a flood fills every
  player's send buffer at once, however, it was also holding on to a single player whose connection had
  stopped taking data. He then sat frozen for about 30 seconds until the game timed him out. If one
  player's buffer stays full on its own for 5 seconds (`Flood.SingleVictimReleaseSeconds`) he is now
  disconnected so he can rejoin straight away, and a flood that hits two or more players is still blocked
  as before.
* **Hitches are named.** With `Perf.Timing` on, each long frame in the log now says which mission objective
  or outcome caused it and how many units a spawn made, and the bot keeps every one in `hitch_log.jsonl`
  with the mission it happened on. Of note, this is how I found a 17-unit convoy that spawned in one frame
  and cost about 90 ms.
* **Three more performance switches, all off by default.** `Perf.SkipVisualEffects` turns off wing vapour,
  propeller spin and the smoke trail emitter, `Perf.SkipServerParticles` stops particle effects filling up
  with particles nobody sees on a server (flares and chaff are left alone), and `Perf.FramePacer` has the
  plugin pace the frames in place of Unity's frame cap. The first two are on on my servers. The frame pacer
  made no difference on Windows and I haven't tested it on a Linux host yet.
* **All of these are in the dashboard.** The three switches, the objective check interval and the stuck player
  release are in the Settings menu, under AI & Performance and Anti-Grief, and they change straight away with no
  restart.
* **Smaller fixes.** The console history keeps 20 copies of one line a minute and counts the rest, given one
  player's full network queue logged the same error 22,075 times in 33 seconds and the day's earlier history
  was trimmed away. The ban log ignores the same offence logged twice within 30 seconds. Mission time warnings
  and the timed chat messages now wait 90 seconds after the server has been empty, as an empty server only
  loads its mission when the first player joins. The deep mission audit's result now survives a bot restart.
  A player whose wreck ejects them after a death no longer gets a landed sortie, and the name taken from a
  player's own game when Steam has none now swaps out characters the name font can't draw, as the game does.

## [1.9.1] 2026-10-12

* **Unnamed players fixed.** A new account with no Steam profile showed as "Pilot" everywhere, given Steam
  has no name to give. The plugin now uses the name the player's own game sent when they joined, and if
  Steam finds the real name later that one takes over. Of note, the player's game picks that name, so it's
  only used when Steam has nothing.
* **Wrong rank tags in the activity feed fixed.** The feed tags lines by name, so a new player shown as
  Pilot got the rank of a different player who is actually called Pilot. A name shared by two or more
  accounts, or the stand-in for a player with no name, now gets no tag, and the line shows exactly what
  the bot wrote.
* **Explosions fixed in the NOBlackBox fork.** The same explosion was being recorded again every half
  second for about 10 seconds, which is why explosions grew slowly out to a few kilometres on the live
  map and in Tacview. Each one is now recorded once, at its real blast radius. The download on the
  [fork's releases page](https://github.com/Tomosnuclearbombos/NOBlackBox/releases) is now the whole
  `NOBlackBox` folder, given the recorder won't start without the unit files that come with it and the
  last release only had the DLL.

## [1.9.0] 2026-10-10

This is the first public release since 1.5.0. It brings the public build up to the plugin, bot and
dashboard my own servers run, minus the parts that only work with my missions or the way my two servers
are set up. The version goes to 1.9 to line up with the plugin on my servers. Of note, the AI limiter
is gone.

### Plugin

* **Lighter on the server.** A fair bit has been tidied up under the hood, so the plugin uses
  noticeably less of the server. It takes units and factions from the game's own lists, which saves a
  search of the whole scene every second, it reads the rank file at most once a second, and it no
  longer rebuilds the player list every frame when nobody is on. The Steam ping lookup has its own
  thread now, so a slow reply from Steam can't hold up a frame.
* **New performance tools.** I've added tools that show exactly where the server spends its time. The
  bot writes a line to `perf_log.csv` once a minute with the player and AI counts, frame time, CPU and
  memory, and with `Perf.Timing` on it adds the breakdown. There are also settings for the frame rate
  the server aims for (`Perf.TargetFps`), the number of worker threads the game uses for physics
  (`Perf.JobWorkers`), and two switches that stop visual work nobody sees on a server.
* **AI planes get off the ground.** Since 0.33, AI planes have been bunching up at one airport. They now
  take off from the three nearest friendly airports, and the taxi and takeoff fixes stop them sitting
  stuck at a busy airfield. A side that is short of AI can also spawn up to three every five seconds
  where the game spawns one, however, the mission's AI limit still applies. The taxi fixes are based on
  parts of Appulcake's AI Plane Unstuck (MIT).
* **High ping kicker added.** Once 13 or more players are on a co-op mission (15 or more on PvP),
  anyone whose ping averages 250ms or more over 30 seconds gets a private warning and is kicked 60
  seconds later unless it drops. This goes off the average so a spike will not get anyone kicked. It
  starts with the highest ping and only kicks as many people as it takes to get the server back down to
  12 (14 on PvP). Of note, rejoining with a high ping gets a player kicked again, and the third kick
  keeps them out until the next mission. Admins are never kicked, and the numbers are all in Game
  Settings.
* **Repeat teamkillers.** Anyone flagged for teamkilling 3 or more times now gets a warning when they
  join the server. Their first teamkill in a match skips the eject and kicks them straight away, which
  resets their rank to 0. Another teamkill that match is a ban.
* **Changing the map early no longer fakes a win.** The server was reading it as the clock running
  out, so it announced a victory and paid the placement bonuses.
* **Annihilate can be switched off per mission.** Annihilate never fires on a mission listed in
  `Annihilate.ExcludeMissions`. I added this given it was ending one of my missions about a minute in.
* **AI limiter removed.** Its caps were 32 AI a side and 64 aircraft in total, which is well above what
  missions normally set, so it wasn't doing much. The stuck aircraft clearing it also did is covered by
  the taxi fixes now.

### Bot

* **Map vote in two rounds.** When a mission ends players get 30 seconds to vote on the mission, then
  30 seconds on its time of day or weather. The winner is announced and the map loads 15 seconds later.
  This is set up in the Missions window, where you pick which missions are variants of which and Map
  voting can be set to two rounds, one round or off, however, one round is still the default. Of note,
  a mission with no variants skips the second round.
* **Safer plugin deploys.** The new plugin is uploaded and checked before the server restarts, and the
  old one is kept. The bot also checks for players again right before the restart, so if someone joins
  during the upload the update waits.
* **Draws finish properly now.** The game has no draw ending, so the bot cuts the mission short when a
  draw is called. It now checks the server accepted the cut and sends it again every 10 seconds if it
  didn't.
* **PvE wins and losses.** The end of mission message on co-op missions now says whether the human
  side (BDF or PALA) won or lost.
* **No countdown on a forced change.** Cutting a mission short used to set off the time remaining
  warnings as the clock dropped. This is fixed.
* **Join lines wait for the name.** The join line waits a few seconds for the player's name to come
  through before it posts.
* **The ballot order is random.** The options are numbered in a different order every vote, so it's not
  always Escalation as !1.
* **The rank list is only sent to the plugin when it changes.**

### Dashboard

* **New layout.** Two columns, and the console has its own window from the Console button.
* **Activity feed.** It goes back as far as the log does with a line marking each day, whispers can be
  filtered by kind, and names show their rank tags.
* **Live map icons.** Units are drawn with icons taken from the game's own models. With the optional
  NOBlackBox recorder installed the map also shows ground vehicles, missiles and bombs, explosions,
  wrecks, gun rounds and flares, and the README has the steps.
* **Teamkill watch list.** Everyone on it is listed in the Moderation window.
* **Sharper maps.** The Heartland and Ignus map images have been redone at a higher resolution.

### Installer and launchers

* **The panel shows the server as running.** When the start command preloads Doorstop the panel used
  to stay on "starting", given the game's ready line never reached its console. The launch wrapper now
  writes that line straight to the panel console.
* **START EVERYTHING.bat fixes.** It never stops a plugin deploy that is running, it repairs PATH when a
  scheduled task starts it, and it closes the old console windows it used to leave behind.
* **Settings.** The AI limiter is out of the setup wizard and the config templates, and the plugin
  config example has the new sections. Game Settings has 113 settings now, all written out in
  `docs/SETTINGS.md`.

### Updating from 1.5.0

* **Live map extras are a separate download.** The updater only brings the bot, the plugin and the
  dashboard's own files, so the unit icons, the sharper maps and the NOBlackBox live map module are in
  `live-map-extras.zip` on the
  [1.9.0 release](https://github.com/Tomosnuclearbombos/nuclear-option-toolkit/releases/tag/v1.9.0).
  Unzip it into the toolkit folder (the one with `cc_web.py` in it) and restart the dashboard. Of note,
  the NOBlackBox part needs the [NOBlackBox recorder](https://github.com/Tomosnuclearbombos/NOBlackBox)
  on the game server, and a fresh install from the Pterodactyl download already has all of it.
