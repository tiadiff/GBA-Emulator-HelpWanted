# Contributing to VB-GBA

Thank you for your interest. You can help with code, by testing games, or by explaining something that is not clear in this project.

## Where to start

The [open tasks](https://github.com/tiadiff/GBA-Emulator-HelpWanted/issues?q=is%3Aissue+is%3Aopen+label%3A%22help+wanted%22) say what is missing, which files to look at and how to know that the work is done. Those marked [good first issue](https://github.com/tiadiff/GBA-Emulator-HelpWanted/issues?q=is%3Aissue+is%3Aopen+label%3A%22good+first+issue%22) do not need experience with emulators.

Before you begin something large, write a comment in the issue, so that two people do not do the same work. If you have a question, open an issue or a [discussion](https://github.com/tiadiff/GBA-Emulator-HelpWanted/discussions). English and Italian are both fine.

## Set up the project

1. Fork the repository and clone your fork.
2. Open `WinFormsApp1.sln` in Visual Studio 2022 with *.NET desktop development*, or build it from the command line:

   ```powershell
   dotnet build WinFormsApp1.vbproj -c Release
   ```

3. Use *Release* to play: *Debug* is much slower.

The emulator is the class `GBACore`, divided into many files in the folder `Core`. The [code map](README.md#code-map) tells what each folder contains. Everything about the hardware is in [GBATEK](https://problemkaputt.de/gbatek.htm).

## Test your changes

- Try at least two games that worked before.
- For the processor, the timing and the memory, run the [mGBA test suite](https://github.com/mgba-emu/suite) or the [test ROMs by jsmolka](https://github.com/jsmolka/gba-tests), and write in the pull request what changed.
- The windows of the *Debug* menu show registers, memory, sprites, tiles and sound while the game runs.

## Send a pull request

1. Create a branch from `main`, for example `feature/gamepad`.
2. Keep each pull request to one subject.
3. Tell what you changed, why, and with which games or test ROMs you tried it.

Never add games, BIOS files or links to them, not even in an issue.
