# benben-pet · 笨笨桌宠

![benben-pet poses](docs/showcase.png)

A Windows desktop pet companion for an AI assistant, built as a native
WinForms app (no WebView, no Electron). Benben lives on your desktop or
inside the assistant's window, reacts to what the assistant is doing, and
can be dragged, thrown, petted, and chatted with.

笨笨桌宠：原生 WinForms 实现的 Windows 桌宠，可待在桌面或 AI 助手
窗口里，随助手工作状态切换姿态。

## Features

- **12 poses**: idle, blink, thinking, reading, working, asking, happy,
  sleepy, dizzy, sulking, drag, landing — with breathing/bobbing motion
- **Drag physics**: elastic follow, throw with gravity, edge bounce,
  squash-and-stretch landing
- **Click to chat**: single click opens a lightweight chat window,
  double click to pet her head, right click for the menu
- **Dual position modes**: on the desktop, or attached inside the
  assistant's window (follows minimize/restore, can be covered by other
  apps); positions saved separately per mode
- **Settings center**: appearance, interaction, position, assistant
  connection, general (autostart, tray, data folder), about
- **State bridge**: write a pose name (optionally `pose|bubble text`) to
  `%USERPROFILE%\.benben\state.txt` and she switches within a second —
  this is how the AI assistant drives her poses while it works
  (thinking → reading → working → happy)

## Run

Requirements: Windows 10/11, .NET Framework 4.8 (built into Windows).
No Visual Studio or SDK needed.

1. Put the folder somewhere fixed
2. Double-click `build.bat` — it compiles `benben-pet.exe` with the
   built-in .NET Framework compiler and launches it
3. Afterwards just run `benben-pet.exe`; keep `assets/` next to the exe

`uninstall.bat` removes autostart, shortcuts, and local data.

## Project layout

- `src/Program.cs` — the whole app (single-file WinForms)
- `assets/*.png` — transparent character sprites, one per pose;
  replace a PNG to reskin
- `character.json` — character metadata
- `tools/crop_sprites.py` — sprite-sheet cropping helper

## Notes

Original implementation. Interaction ideas (drag/throw, petting, idle
poses, state-file bridge) were inspired by existing desktop-pet projects;
code and artwork here are original to this project.
