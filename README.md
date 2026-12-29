# RadioBridge

Voice and text for pilots and controllers of a flight simulator on Roblox, as on a real aircraft radio.

Roblox itself has no radio. RadioBridge runs beside the game, or beside the controllers' radar screen, on your Windows PC. Hold a key and talk: whoever is on the same frequency and near enough hears you. Or write to them.

![The window](docs/window.png)

## Use it

1. Download the zip from [Releases](https://github.com/ONDER1E/RadioBridge/releases), unpack it and start `RadioBridge.exe`. It is not signed, so Windows may warn about an unknown program: "More info", then "Run anyway". Or [build it yourself](#build-it-yourself).
2. Press **Sign in**. Your browser opens the simulator's website, where you sign in with Roblox. You have to be a member of its Discord server. If the browser says that it cannot connect in the end, copy its address into the box in RadioBridge.
3. Choose your **talk key**: a key, a mouse button or a stick button. It works while the game is in front.
4. Fly or control. The window says who you are and what your radio has.

| | How it works |
|---|---|
| Pilots | You are on the frequencies of your aircraft's two radios, and talk on one. Change them in either place: tick another frequency here, or type `freq 118.505`, `com2 121.500` or `talk 2` in the game. The other one follows |
| Controllers | You are on the frequency of your position. Tick others to hear them, or to talk on several of your airport at once |
| ATIS | A controller can broadcast the ATIS of their airport: tick it in the window. RadioBridge reads the server's text out with a voice of Windows, sends it round and round on the airport's ATIS frequency, and takes the new text whenever it changes. It is off until you tick it, and only one controller at a time does it for an airport |
| How far | It goes by height, as in reality. An aircraft on the ground is heard for a few miles, two high ones for hundreds. Far away it gets noisy |
| Writing | What you write at the bottom right goes out on the frequency that you talk on, to those who would hear you there. `.msg BAW123 hello` is private, and so is the chat that opens when you choose somebody under "Heard lately" and press "Write to". What begins with your callsign is light blue and makes a sound. Controllers can also read and write on the website's radar screen |
| Commands | `.atis EGLL` and `.metar EGLL`, `.com1 118.505` and `.com2 121.500`, `.com 2` to talk on the second radio, `.ignore BAW123`, `.wallop` to call the staff. `.help` shows them all, and the arrow keys bring back what you wrote |
| Two at once | Nobody understands either of them |
| Somebody disturbs | Choose them under "Heard lately" and press Mute. It stays so. Tell a moderator too |

## Good to know

- **Your voice is not sent unless you hold the talk key**, and nothing is recorded. While you are signed in, Windows shows that the microphone is in use, because opening it only when you press the key would cut off your first word.
- **What you write is kept on the simulator's server for a while**, also in private chats, so that its staff can look into complaints. Only they can read it.
- Without a microphone you still hear everybody, and can write.
- "Stay on top of the game" keeps the window in front, so that you see messages while you fly.
- The ATIS needs an English voice in Windows, which most have. While nobody listens to it, nothing is sent.
- After 60 seconds without a pause it thinks that your key is stuck, and stops sending.
- It takes about a quarter of a second from your mouth to somebody's ear.
- It keeps one small file: `%APPDATA%\RadioBridge\settings.txt`. The key of your sign-in in there is locked with your Windows account.
- **Tested so far** between two PCs, one with a microphone and one only listening. Please open an issue and say how it went with yours.

## Build it yourself

With the compiler that is already in Windows, so there is nothing to install:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1          # makes out\RadioBridge.exe
powershell -ExecutionPolicy Bypass -File build.ps1 -Test    # runs the tests
```

Your copy asks for the address of the website when you sign in. `-Site https://the.address` puts it in.

| File | What is in it |
|---|---|
| `src/Sound.cs` | The codec, the radio sound, waiting for late sound, mixing |
| `src/Radio.cs` | What the server says, what is sent and what is heard |
| `src/Texts.cs` | The messages, the private chats and the commands |
| `src/Speech.cs` | Reading the ATIS out and broadcasting it |
| `src/Line.cs` | The connection, and signing in with the browser |
| `src/Devices.cs` | Microphone, headphones, talk key, settings |
| `src/Window.cs` | The window |

## Licence

The source is open to read, use and change for personal, educational and non-commercial purposes. Selling it, using it commercially or distributing it is not allowed. The exact words are in [LICENSE](LICENSE). The libraries in `lib` have their own licences, see [NOTICE.txt](NOTICE.txt).
