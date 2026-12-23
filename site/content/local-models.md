---
title: Local models
summary: Run models on this machine with llama.cpp, or point the app at a local server you already run.
group: Guide
order: "10"
---

The **Local server** provider serves models from a model server on this machine or your network: LM Studio, llama.cpp's `llama-server`, vLLM, or Ollama's OpenAI-compatible endpoint. It needs no key and no account, and nothing leaves the machine.

## Point at a server you run

Open **Settings**, go to **API Keys**, and enter the server's address under **Local server** - for example `http://127.0.0.1:1234` for LM Studio. **Test** reads the server's model list so a wrong address is caught before it is saved. Leave the field blank and the provider is not offered at all.

## Let the app run llama.cpp for you

If you already have llama.cpp installed, the app can find `llama-server.exe`, download models for it, and start and stop the server for you.

1. Open **Settings** and go to **Local models**. The page looks for `llama-server.exe` on your PATH and in the usual install folders. If it is somewhere else, enter the path to `llama-server.exe` and press **Detect**. The app never downloads or installs llama.cpp itself.
2. Search Hugging Face for a model and press **Files** on a repository. The repository's whole GGUF files are listed with their size, smallest first. Pick a quantization and press **Download**. The file lands in the models folder (by default `%LOCALAPPDATA%\eThangAgent\models`), a partial download resumes where it stopped, and the finished file is renamed into place in one move.
3. Press **Run** on an installed model. The app starts `llama-server` on a free loopback port with that model, waits until the server answers its own health check, and points the local server address at it. The model appears in the model search right away.
4. Press **Stop server** when you are done. Closing the workspace or the app stops the server too.

A gated repository needs a Hugging Face access token; enter one on the same page. The token is stored encrypted on this machine, like the provider keys.

:::Callout{tone="note"}
Downloaded model files are the one thing the app writes outside its own database. They are yours to move or delete, and the models folder is yours to choose.
:::

## What the app starts

One `llama-server` process runs one model. Starting another model stops the one that was running. The server runs on `127.0.0.1` on a free port, with all layers offloaded to the GPU (`-ngl 99`, which a CPU-only build ignores) and a context window of 8192 tokens. The model is listed under its file name without the extension.

## Next steps

- [Getting started](/docs/getting-started): connect a hosted provider and open a workspace.
- [Sessions and agents](/docs/sessions): choosing a model and running a turn.
