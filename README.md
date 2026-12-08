# Teleprompt

A voice-following teleprompter for Windows. The script sits in a black "notch" at the
top-center of the screen, right below the webcam, and scrolls as you read it out loud.

## Download and run

1. Open the [Releases](../../releases) page and download `Teleprompt-win-x64.zip` from the latest release.
2. Unzip it and run `Teleprompt.exe`. Nothing else needs to be installed.
3. Windows may say *"Windows protected your PC"*, because the app isn't code-signed. Click
   **More info › Run anyway**.

The first time you use a language, its speech model (30–80 MB) is downloaded automatically.

**Requirements:** Windows 10 (version 2004 or later) or Windows 11, and a microphone. ARM64 PCs
run the app through Windows' built-in x64 emulation.

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone <this repository's URL>
cd teleprompt
dotnet run                                   # build and start the app
dotnet run --project tests/TrackerTests.csproj   # run the tests

# Build the same single-file exe as the releases (bundles .NET, ~90 MB):
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

Pushing a version tag (for example `git tag v1.0.0` then `git push origin v1.0.0`) makes GitHub
Actions build the exe and publish it as a release.

## Speech recognition

Teleprompt uses [Vosk](https://alphacephei.com/vosk/), an offline speech recognizer. Nothing leaves
your PC. The first time you use a language, its model (30–80 MB) is downloaded to
`%LOCALAPPDATA%\Teleprompt\models`. The app records the microphone itself, so it keeps listening
while you present in another app. (Windows' built-in online engine stops listening whenever its app
isn't the focused window, so it can't be used for a teleprompter.)

For alphabetic scripts, the recognizer is steered towards the script's sentences and words, which
makes it very accurate when you read the script; ad-libs mostly come out as nothing.

If a model can't be downloaded, the older Windows (SAPI) offline engine is used as a fallback.

**Microphone:** choose one in the editor, which shows a live level meter, or keep the Windows
default. The dot on the notch pulses with your mic level.

**Japanese (romaji scripts):** add Japanese in Windows (*Settings › Time & language › Language & region ›
Japanese › Language options*: this installs the Japanese IME that reads Japanese text), then pick
Japanese as the language in the editor. Recognized Japanese is read with the IME, converted to romaji
and matched syllable by syllable, so word spacing and spelling variants (ō/ou/oo, shi/si, は = wa)
don't matter.

Speech is matched against the script with fuzzy alignment. Ad-libs and misheard words are
ignored, and skipped or repeated sentences are followed after a couple of confirming words.
Chinese, Japanese and Korean scripts are matched per character.

## Controls

| Action | How |
| --- | --- |
| Pause / resume listening | Ctrl+Alt+Space, or the mic button |
| Previous / next line | Ctrl+Alt+↑ / ↓, or mouse wheel over the text |
| Global scroll mode | Ctrl+Alt+S, or the mouse button on the notch: the wheel scrolls the script from anywhere (and doesn't reach other apps while on) |
| Jump to a word | Click it |
| Back to start | Ctrl+Alt+Home |
| Edit script & settings | Ctrl+Alt+E, or the pencil button |
| Hide / show overlay | Ctrl+Alt+H |
| Move the notch | Drag the status line; double-click it to snap back under the camera |

The overlay never takes keyboard focus. By default it is hidden from screen sharing and
recordings; you can change that in the editor.

Settings and the script are saved to `%APPDATA%\Teleprompt\settings.json`. Each session writes
what the recognizer heard and where the tracker moved to `%APPDATA%\Teleprompt\speech-log.txt`,
which helps diagnose tracking problems.

## Tests

```powershell
dotnet run --project tests     # script-alignment scenarios
```
