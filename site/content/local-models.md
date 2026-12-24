---
title: Local models
summary: Point the Local server provider at a model server you already run on this machine.
group: Guide
order: "10"
---

The **Local server** provider serves models from a model server running on this machine or your network: Llama (llama.app), LM Studio, Ollama, or vLLM. It needs no key and no account, and nothing leaves the machine.

## Addresses

| Server | Address it listens on out of the box |
| --- | --- |
| Llama (llama.app) | `http://127.0.0.1:9931` |
| LM Studio | `http://127.0.0.1:1234` |
| Ollama | `http://127.0.0.1:11434` |
| vLLM | `http://127.0.0.1:8000` |

Any other server that publishes an OpenAI-compatible `/v1/models` list works the same way: enter the address it listens on.

## Point the provider at a server

Open **Settings**, go to **API Keys**, and enter the server's address under **Local server**.

- **Detect** asks those four loopback addresses for their model list and lists every server that answered, with its address and how many models it offers. **Use** fills the address field with the server you pick. Detect only reports what answered; the provider is configured by the address field and the save that follows it.
- **Test** reads the model list at the address in the field, so a wrong address or a server that is not running is caught before it is saved.

Leave the field blank and the provider is not offered at all. A server that is configured but not running is not an error here: its models do not appear until it is.

## What the app reads from the server

The model list comes from the server's own `/v1/models` endpoint. Where the server publishes a model's context window, the model search shows it: llama.cpp and llama.app report it per model, and vLLM reports `max_model_len`. A server that publishes only model ids is read as an id list, and the app then asks the server's own detail endpoints for the window: Ollama's `/api/ps` states the window each loaded model is served at and its `/api/show` states the model's trained window, and the loaded window wins over the trained one. A model whose window no endpoint states is shown as `context unknown` and cannot be budgeted, so it does not run.

The address applies to every workspace.

## Reasoning models

When a local reasoning model reports its thinking in `reasoning_content`, the app keeps that reasoning on the assistant message and sends it back as `reasoning_content` on the next request. A server whose chat template preserves reasoning in history (llama.cpp, vLLM) reads it back into the prompt; a server that does not know the member ignores it. The reasoning never enters the answer text the model reads as its own words, and a model that reports no reasoning sends none.

Reasoning sent back occupies context, so a conversation with a reasoning model fills the window faster than the same conversation with a model that does not reason.

## Next steps

- [Getting started](/docs/getting-started): connect a hosted provider and open a workspace.
- [Sessions and agents](/docs/sessions): choosing a model and running a turn.
