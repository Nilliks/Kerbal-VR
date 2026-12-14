This mod is still in very early development. The primary focus is on flying a ship in IVA and moving around in EVA. As such no other scenes are supported: map mode, VAB, any kind of UI interaction, etc. Keeping that in mind, you are welcome to try it out and report any issues or feedback.

Installation Guide (Start Here): https://github.com/JonnyOThan/Kerbal-VR/wiki/Installation-Guide

## Installing (this fork)

1. Install the dependencies (see `KerbalVR-Dependencies.ckan`).
2. Copy the `GameData/KerbalVR` folder into your KSP `GameData` folder.
3. Start KSP.  The first time, Kerbal VR asks to enable VR in the game's files; choose **Enable VR and restart**.  The game closes, one file (`KSP_x64_Data/globalgamemanagers`) is changed, and the game starts again.

That is all: `vrinstaller.exe` and copying the `KSP_x64_Data` folder are no longer needed: on first start the mod copies its two native VR files into `KSP_x64_Data/Plugins` itself (they still work and are still in the download).

The game always starts on the monitor with VR off.  SteamVR and the headset are only started when you toggle VR mode (Alt+V by default).

The original game file is kept next to the changed one as `globalgamemanagers.KerbalVR-original`.  To undo the change, copy it back over `globalgamemanagers`, or verify the game files in Steam.  If Steam restores the file, Kerbal VR simply asks again.

Please join the discord for updates and discussion: https://discord.gg/vBDzZAq3AF

Video collection on Youtube: https://www.youtube.com/playlist?list=PLDO10NRxfG07Y43LoyW83pbSMfKHhReal

How to fly: https://github.com/JonnyOThan/Kerbal-VR/wiki/User-Guide

Note: this is a fork of Kerbal-VR originally created by @Vivero. This version uses Unity's native VR systems to render, which means it generally performs better but doesn't support special effects or UI out of the box. I've also added an extensive interaction system for manipulating switches, buttons, knobs, etc. in IVA.
