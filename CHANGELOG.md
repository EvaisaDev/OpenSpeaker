# Changelog

## [0.9.0] - 2026-12-23

### Other
- Code style changes + other stuff ([`e62d743`](https://github.com/EvaisaDev/OpenSpeaker/commit/e62d743))
  - added fish s3-pro and s3-pro-free
  - Chat messages are now read in the order they were sent (hopefully)
  - A failed message can no longer stop the whole tts queue
  - Deleted messages are now skipped while processing
  - Clearing and skipping while the queue is paused now also affects the next message
  - There is now a resume button in the UI
  - The program should lag less when chat is wilding.
  - Fixed UI issue in the login screen
  - Cleaned up the logs
  - A bunch of code style changes (ran a formatter thing on the entire code base)
- Fix empty text elevenlabs ([`c151551`](https://github.com/EvaisaDev/OpenSpeaker/commit/c151551))

## [0.8.0] - 2026-11-20

### Other
- Lua C API ([`3a30384`](https://github.com/EvaisaDev/OpenSpeaker/commit/3a30384))
  add lua C api support

## [0.7.0] - 2026-11-01

### Other
- Switch authentication to device flow ([`3aaa3f6`](https://github.com/EvaisaDev/OpenSpeaker/commit/3aaa3f6))
  - Switched authentication method to device flow
  - Added generation timeout setting

## [0.6.9] - 2026-10-02

### Other
- i never published this?? ([`78f9378`](https://github.com/EvaisaDev/OpenSpeaker/commit/78f9378))
  - Word Dictionary added i guess

## [0.6.8] - 2026-09-25

### Other
- voiceswitcher improvements ([`e0f2257`](https://github.com/EvaisaDev/OpenSpeaker/commit/e0f2257))
  - ! commands should now work as voice switches
  - voice switch alias list now has a search bar

## [0.6.7] - 2026-09-24

### Other
- Add voice switches system ([`b41f7b8`](https://github.com/EvaisaDev/OpenSpeaker/commit/b41f7b8))
  - Added a new voice switches system to the settings tab.
     - Allows you to define per user voice switches which lets users switch their voice to a different voice mid sentence.

## [0.6.6] - 2026-09-23

### Other
- fuck this shit ([`0399093`](https://github.com/EvaisaDev/OpenSpeaker/commit/0399093))
- more changes to the api ([`5d7fef3`](https://github.com/EvaisaDev/OpenSpeaker/commit/5d7fef3))

## [0.6.5] - 2026-09-23

### Other
- more changes to the api ([`5d7fef3`](https://github.com/EvaisaDev/OpenSpeaker/commit/5d7fef3))

## [0.6.4] - 2026-09-23

_No notable changes._

## [0.6.3] - 2026-09-23

### Other
- new lua api stuff ([`0133047`](https://github.com/EvaisaDev/OpenSpeaker/commit/0133047))

## [0.6.1] - 2026-09-21

### Other
- Update FishAudioEngine.cs ([`4f45877`](https://github.com/EvaisaDev/OpenSpeaker/commit/4f45877))

## [0.6.0] - 2026-09-19

### Other
- fix shit ([`8520d2c`](https://github.com/EvaisaDev/OpenSpeaker/commit/8520d2c))
  - Add syncing between sessions
  - Fix some commands

## [0.5.15] - 2026-09-17

### Other
- fix some issues ([`710abaa`](https://github.com/EvaisaDev/OpenSpeaker/commit/710abaa))
  - Pregenerated mode should no longer break queue clearing and such.
  - Pause and resume button should work properly now.

## [0.5.14] - 2026-09-14

### Other
- Filters couldn't be disabled ([`276fee7`](https://github.com/EvaisaDev/OpenSpeaker/commit/276fee7))
  - Now filters can be disabled maybe

## [0.5.13] - 2026-09-01

### Other
- Maybe fix login issue ([`0bfc12f`](https://github.com/EvaisaDev/OpenSpeaker/commit/0bfc12f))
  - This surely fixes login issue which happens when your computer is shit

## [0.5.12] - 2026-09-01

_No notable changes._

## [0.5.11] - 2026-08-25

### Other
- Forgot to add a changelog ([`47bc379`](https://github.com/EvaisaDev/OpenSpeaker/commit/47bc379))
  whoospy.
  - Hopefully emote spam should no longer clog the queue
  - Clear should now properly empty the queue.
  - I hate it here
- surely works good ([`09f9e13`](https://github.com/EvaisaDev/OpenSpeaker/commit/09f9e13))

## [0.5.10] - 2026-08-23

### Other
- solve auth issue? ([`2f4fcca`](https://github.com/EvaisaDev/OpenSpeaker/commit/2f4fcca))

## [0.5.9] - 2026-08-16

### Other
- Update UserService.cs ([`af07d46`](https://github.com/EvaisaDev/OpenSpeaker/commit/af07d46))

## [0.5.8] - 2026-08-10

### Other
- better search ([`cae3e4d`](https://github.com/EvaisaDev/OpenSpeaker/commit/cae3e4d))
  - FishAudio search now sorts by exact name match first.
  - FishAudio search now supports @userid to only show results by a fishaudio user. (find in browser url)
  - FishAudio search now supports #voiceid to find a specific voice by ID. (find in browser url)

## [0.5.7] - 2026-07-29

### Other
- More API stuff ([`faca0d6`](https://github.com/EvaisaDev/OpenSpeaker/commit/faca0d6))
  - Status fields
  - Buttons

## [0.5.6] - 2026-07-29

_No notable changes._

## [0.5.5] - 2026-07-29

### Other
- New API features ([`647bfd8`](https://github.com/EvaisaDev/OpenSpeaker/commit/647bfd8))
  - New websocket client API
  - OnBeforeSpeak callback
  - is_self argument for callback

## [0.5.4] - 2026-07-28

### Other
- New API functions ([`51f1cde`](https://github.com/EvaisaDev/OpenSpeaker/commit/51f1cde))
  - Added extension storage API for storing persistent data.

## [0.5.3] - 2026-07-26

### Other
- More extension features! ([`1fd770e`](https://github.com/EvaisaDev/OpenSpeaker/commit/1fd770e))
  - Added "file" setting type for extensions
  - Added queue.playing() / queue.list()
  - Added queue.stop(id)
  - Added queue.remove(id)
  - Added ws.broadcast(type, data)
  - Added OnWsCommand(command, data) callback
  - Fixed extension tab layout to allow for longer labels.

## [0.5.2] - 2026-07-25

### Other
- Update AppBootstrapper.cs ([`fb83650`](https://github.com/EvaisaDev/OpenSpeaker/commit/fb83650))

## [0.5.1] - 2026-07-25

### Other
- fix volume slider ([`651da6a`](https://github.com/EvaisaDev/OpenSpeaker/commit/651da6a))

## [0.5.0] - 2026-07-24

### Other
- Fix Streamer.Bot integration ([`f1a0f3c`](https://github.com/EvaisaDev/OpenSpeaker/commit/f1a0f3c))
  - Fixed Streamer.Bot integration (Speaker.Bot integration emulation)

## [0.4.4] - 2026-07-24

### Other
- New websocket API ([`7678f8d`](https://github.com/EvaisaDev/OpenSpeaker/commit/7678f8d))
  - Added dedicated websocket server for speaker.bot emulation.
  - Added new websocket server for our own OpenSpeaker API.
  - OpenSpeaker websocket server now sends a message when starting and stopping an utterance.

## [0.4.3] - 2026-07-21

### Other
- Small updates ([`be3c36e`](https://github.com/EvaisaDev/OpenSpeaker/commit/be3c36e))
  - Added option to convert all text to lowercase before speaking.
  - Added ability to see a list of aliases which use a voice from a given voice engine. (in the speech engine list, under settings)

## [0.4.2] - 2026-07-08

### Other
- Small lua api changes ([`b51fff6`](https://github.com/EvaisaDev/OpenSpeaker/commit/b51fff6))
  - Added proper luadoc
  - Updated lua api docs
  - Added OnChat callback which runs BEFORE any filters.

## [0.4.1] - 2026-07-08

_No notable changes._

## [0.4.0] - 2026-07-08

### Other
- Extension Rework ([`2aa7ca5`](https://github.com/EvaisaDev/OpenSpeaker/commit/2aa7ca5))
  - Extensions now have a 16ms update loop, extensions can define `OnUpdate()` as a callback.
  - Added chat.send(msg) API for extensions.
  - dofile/loadfile/require are now relative to the extension folder and relative to the root folder so both `dofile("foo.lua")` and `dofile("extensions/extension1/foo.lua")` should work.
  - Added keybind system, currently not used in the app but can be used by extensions.
  - Added keybind setting type for extensions.
  - Updated lua api docs

## [0.3.13] - 2026-07-06

### Other
- Fix crash when spamming chat ([`8e9adea`](https://github.com/EvaisaDev/OpenSpeaker/commit/8e9adea))
- fix ([`8a60caa`](https://github.com/EvaisaDev/OpenSpeaker/commit/8a60caa))
- Add kofi button to release notes ([`560dc88`](https://github.com/EvaisaDev/OpenSpeaker/commit/560dc88))
  Added a Ko-fi button
- Update README.md ([`28fea5c`](https://github.com/EvaisaDev/OpenSpeaker/commit/28fea5c))

## [0.3.12] - 2026-06-30

### Other
- Small update ([`28c7cb9`](https://github.com/EvaisaDev/OpenSpeaker/commit/28c7cb9))
  - Added ability to remove voice aliases with right click
  - Added check to prevent duplicate voice alias names.
- Update generate-changelog.ps1 ([`9e00953`](https://github.com/EvaisaDev/OpenSpeaker/commit/9e00953))

## [0.3.11] - 2026-06-26

### Documentation
- update changelog for 0.3.10 ([`5378928`](https://github.com/EvaisaDev/OpenSpeaker/commit/5378928))

### Other
- Update :3 ([`9366499`](https://github.com/EvaisaDev/OpenSpeaker/commit/9366499))
  - Added bot account login for if you want command replies to be sent by a bot account.
  - Fixed lead moderators not counting as mods. (thanks for the dogshit API twitch)
  - Added new menu for changing the built-in commands and their permissions.
  - Fixed command replies (probably)

## [0.3.10] - 2026-06-25

### Documentation
- update changelog for 0.3.9 ([`d9587f6`](https://github.com/EvaisaDev/OpenSpeaker/commit/d9587f6))

### Other
- Multiple small changes ([`42d4105`](https://github.com/EvaisaDev/OpenSpeaker/commit/42d4105))
  - Treat symbols as spaces setting now lets you define a list of symbols to split by.
  - Command prefixes are now detected in replies.
  - Commands are no longer spoken out loud if they were in a reply.
- make free the default model ([`d27097d`](https://github.com/EvaisaDev/OpenSpeaker/commit/d27097d))
  - Mash the free model the default for fish audio!

## [0.3.9] - 2026-06-25

### Documentation
- update changelog for 0.3.8 ([`23704a3`](https://github.com/EvaisaDev/OpenSpeaker/commit/23704a3))

### Other
- Small patch ([`05d0b98`](https://github.com/EvaisaDev/OpenSpeaker/commit/05d0b98))
  - Fixed the voice volume slider.
  - Allow voice slider to go up to 200% volume
  - Allow pressing delete or backspace to remove a voice from an alias

## [0.3.8] - 2026-06-24

### Documentation
- update changelog for 0.3.7 ([`3746093`](https://github.com/EvaisaDev/OpenSpeaker/commit/3746093))

### Other
- better fish tts handling! ([`8b91073`](https://github.com/EvaisaDev/OpenSpeaker/commit/8b91073))
  - Fish Audio voices are now handled differently
     - Instead of loading all the voices (impossible task), we do not preload any fish audio voices and instead have a separate dropdown for selecting a voice and searching their database.

## [0.3.7] - 2026-06-24

### Documentation
- update changelog for 0.3.6 ([`ed19672`](https://github.com/EvaisaDev/OpenSpeaker/commit/ed19672))

### Other
- null checks and shit ([`63ce66e`](https://github.com/EvaisaDev/OpenSpeaker/commit/63ce66e))
  - Added null checks to some of the TTS engines

## [0.3.6] - 2026-06-24

### Other
- finish removing fakeyou ([`cd64207`](https://github.com/EvaisaDev/OpenSpeaker/commit/cd64207))

## [0.3.4] - 2026-06-24

### Other
- fix resemble audio parsing. ([`0788b8f`](https://github.com/EvaisaDev/OpenSpeaker/commit/0788b8f))
  Fixed audio parsing for Resemble.AI (hopefully)

## [0.3.0] - 2026-06-23

### Other
- Fix changelog workflow ([`bb50d61`](https://github.com/EvaisaDev/OpenSpeaker/commit/bb50d61))
- Add changelogs ([`4a7ebf2`](https://github.com/EvaisaDev/OpenSpeaker/commit/4a7ebf2))
  - Added changelog in the app after updating.
- A bunch of fixes and shit ([`9bb027d`](https://github.com/EvaisaDev/OpenSpeaker/commit/9bb027d))
  - Simplified parts of the codebase down to be less of a mess.
  - ITtsEngine -> HttpTtsEngine
  - Fixed a few memory leaks.
  - Properly handle default TTS
  - Default alias selection menu is now a dropdown.
  - Improved cheer emote stripping.
  - Refactored a bunch of UI shit.
  Please tell me if there is issues thanks :)
- Add migration instructions to README ([`f73bf9c`](https://github.com/EvaisaDev/OpenSpeaker/commit/f73bf9c))
  Added migration instructions from speakerbot.
- Update README.md ([`4fc9537`](https://github.com/EvaisaDev/OpenSpeaker/commit/4fc9537))
- Reorganized the codebase to make more sense, because this shit was awful ([`62b4304`](https://github.com/EvaisaDev/OpenSpeaker/commit/62b4304))
- improvements ([`77f4b1f`](https://github.com/EvaisaDev/OpenSpeaker/commit/77f4b1f))
- WIP ([`7c22dbc`](https://github.com/EvaisaDev/OpenSpeaker/commit/7c22dbc))
- Initial commit ([`52f0c5d`](https://github.com/EvaisaDev/OpenSpeaker/commit/52f0c5d))











































