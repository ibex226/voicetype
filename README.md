# VoiceType

Self-hosted voice typing for Windows and Android. You speak, and clean text appears
in the app you are working in. You run the server and connect your own models.

[Русская версия](README.ru.md)

## How it works

1. The Windows or Android client records your voice and sends it to your server.
2. The server turns speech into text with Whisper or another model you choose.
3. A language model removes filler words and fixes punctuation. You can turn this off.
4. The client inserts the text at the cursor.

The server also has a web account area: history, devices, users, limits and usage.
The interface is in Russian, English and Turkish.

## Models

No keys are included. Put your own in `server/.env`.

| Setting | Values |
| --- | --- |
| `STT_ENGINE` (speech to text) | `groq`, `openai`, `local` (faster-whisper on your machine) |
| `LLM_PROVIDER` (text clean-up) | `groq`, `openai`, `anthropic`, `none` |
| `STT_BASE_URL`, `LLM_BASE_URL` | any OpenAI-compatible server: Ollama, LM Studio, vLLM, OpenRouter |

With `STT_ENGINE=local` and a local LLM (or `none`), audio and text stay on your machine.
Your `OPENAI_API_KEY` is sent only to OpenAI. Custom servers use `STT_API_KEY` and `LLM_API_KEY`.

## Start the server

You need Docker.

```bash
cd server
cp .env.example .env     # set VOICETYPE_TOKEN, ADMIN_USER, ADMIN_PASSWORD and your model
docker compose up -d --build
```

Open http://127.0.0.1:8787 and sign in. To use VoiceType from other devices, put a reverse
proxy with HTTPS (Caddy, nginx) in front of port 8787. Do not expose the port without HTTPS.

For local speech recognition set `LOCAL_WHISPER=1` and `STT_ENGINE=local` before the build.
The model is downloaded on first use.

Names and terms that recognition gets wrong go into `server/dictionary.txt`.

## Build the clients

Windows, built on Linux with Mono:

```bash
cd windows && ./build.sh      # creates VoiceType.exe
```

Android, needs JDK 17 and the Android SDK:

```bash
cd android && ./gradlew assembleRelease
```

The release build is signed with the debug key. Use your own key if you distribute the app.
Enter the address of your server in the client and sign in.

## Tests

```bash
python3 server/test_basic.py
mono windows/VoiceType.exe --selftest
cd android && ./gradlew test
```

## Good to know

- Code comments are mostly in Russian.
- The clean-up prompts are tuned for Russian, English and Turkish.
- macOS, Linux desktop and iOS clients do not exist yet.

## License

[MIT](LICENSE). The Roboto font files in `server/static/fonts` have their own license from Google.
