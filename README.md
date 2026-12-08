# Teleprompt

A voice-following teleprompter for Windows. The script sits in a black "notch" at the
top-center of the screen, right below the webcam, and scrolls as you read it out loud.

## Run

```powershell
dotnet run                     # from this folder
# or build a single exe:
dotnet publish -c Release -r win-x64 -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true --self-contained false
# -> bin\Release\net10.0-windows10.0.19041.0\win-x64\publish\Teleprompt.exe
```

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
