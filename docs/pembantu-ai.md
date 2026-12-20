# Pembantu AI: on-premise LLM deployment

PMHS 2.0 uses an open-weight large language model that runs on APAD's own infrastructure (MyGovCloud@PDSA). No prompt or
answer is sent to an outside AI service. This note covers how the pieces fit, the production recipe and sizing.
Everything marked GUESS needs confirming with APAD/BAT and the hosting provider.

## How it fits

```
Browser ──► Pmhs.Web (portal) ──► Pmhs.Api ──► model server (OpenAI-compatible: /v1/chat/completions, /v1/models)
                │ relays the chat      │ PengawalAi: switches, roles, limits, masking, usage log
                │ event stream         │ PangkalanPengetahuan: full-text search over ai.petikan + tadbir.soalan_lazim
                                       ▼
                                 PostgreSQL (schema ai)
```

- The API is the only component that calls the model server. Put the model server on a private network segment reachable
  from the API only, and protect it with `--api-key` (vLLM). The key goes in `Llm:KunciApi` from OpenBao.
- `Llm:UrlAsas` and `Llm:ModelLalai` are deployment settings. They are not admin settings on purpose: an editable URL would
  let the admin screen make the API send requests to any internal host.
- Everything else (which features are on, who may use them, model per feature, prompts, limits, retention) is edited in
  Pentadbiran > Pembantu AI and Parameter sistem (group `llm`).

## Production recipe (vLLM)

vLLM (Apache-2.0) serves an OpenAI-compatible API with continuous batching, so many officers can use it at once.

```bash
# Weights are copied into the cluster once (no internet access needed at run time).
export HF_HUB_OFFLINE=1
vllm serve /models/Qwen-SEA-LION-v4.5-27B-IT \
  --served-model-name aisingapore/Qwen-SEA-LION-v4.5-27B-IT \
  --api-key "$PMHS_LLM_KEY" \
  --max-model-len 16384 \
  --gpu-memory-utilization 0.90 \
  --host 0.0.0.0 --port 8000
```

API settings: `Llm__UrlAsas=http://llm.pmhs.internal:8000`, `Llm__ModelLalai=aisingapore/Qwen-SEA-LION-v4.5-27B-IT`,
`Llm__KunciApi` from OpenBao.

### Model choice (GUESS)

| Model | Why | Notes |
|---|---|---|
| `aisingapore/Qwen-SEA-LION-v4.5-27B-IT` (default) | Tuned for Southeast Asian languages including Bahasa Melayu; open weights | Confirm the licence terms with APAD legal before production |
| `Qwen2.5-7B-Instruct` / `Qwen2.5-14B-Instruct` | Apache-2.0, smaller, good fallback on a single smaller GPU | Bahasa Melayu weaker than SEA-LION |
| `Qwen2.5-1.5B-Instruct` | Laptops and CI only | Not for officers |

Avoid Qwen2.5-3B and -72B: their licences are not Apache-2.0. Any model with an OpenAI-compatible server works; changing
model is a setting, not a code change.

### Sizing (GUESS: to be refined in the SRS/SDS workshops)

| Setup | Hardware | Expectation |
|---|---|---|
| 27B, BF16 | 1 × 80 GB GPU (A100/H100) or 2 × 48 GB (L40S, tensor parallel 2) | ~20–40 concurrent officers, first words in 1–2 s |
| 27B, AWQ/GPTQ 4-bit | 1 × 24–48 GB GPU (L4, A10, L40S) | Smaller batches; quality slightly lower |
| 7B, 4-bit, CPU only (dev) | 4–8 vCPU, 8 GB RAM | 3–5 words/s; chat answers 1–2 minutes; raise `llm.tamat_masa_saat` |

The proposal's 5-second response requirement applies to normal screens. AI answers stream word by word, so the first words
appear quickly on a GPU even when the full answer takes longer. CPU-only hosting is not suitable for production.

## Development

```bash
docker compose --profile llm up -d          # Ollama on :11434 and pulls qwen2.5:7b (about 4.7 GB) once
dotnet run --project src/Pmhs.Api --launch-profile http
```

`appsettings.Development.json` points at `http://localhost:11434` with model `qwen2.5:7b`. With no GPU, use a smaller
model: `PMHS_LLM_MODEL=qwen2.5:1.5b docker compose --profile llm up -d` and `Llm__ModelLalai=qwen2.5:1.5b`.
Without Docker or a model, `python3 scripts/llm_palsu.py` answers on the same port with canned text (CI uses it).

## Tanya APAD (public chatbot)

Anonymous visitors on the public portal and in the public app ask about APAD services, offices, licence classes,
complaint status, bus arrivals and service notices.

- **Grounding.** `PangkalanPengetahuan.CariAwamAsync` searches only `ai.dokumen` rows with `awam = true`, `tadbir.soalan_lazim`,
  `tadbir.pejabat`, `tadbir.talian_awam` and licence classes with a description. Live data (`DataLangsungAwam`) is found by
  rules, not by the model: complaint reference regex, stop code or name, notice keywords. It is fenced as data in the prompt.
- **Limits.** `llm_awam.had_seminit_pelawat` 5, `had_sehari_pelawat` 50, `had_sehari_semua` 5000, `serentak_maks` 4,
  `panjang_mesej_maks` 500, `mesej_sesi_maks` 30 (all GUESS). Visitor key = HMAC-SHA256 of the client IP with
  `ChatbotAwam:GaramPelawat` (set it in production so limits survive restarts). The portal passes the real IP in
  `X-Pmhs-Ip-Awam` only when `Awam:PercayaPengepalaIpPortal` is on.
- **Storage.** Sessions and messages in `ai.sesi_awam` / `ai.mesej_awam`, deleted after `llm_awam.simpan_sesi_hari` (30).
  Set `llm_awam.simpan_teks` to 0 to keep only counts, timings and feedback.
- **Sizing.** Public traffic shares the GPU with staff features. `serentak_maks` caps public load; size vLLM for the expected
  peak (GUESS: 4 concurrent public answers + staff use on one 48 GB GPU with the 27B model at 4-bit).
- **Open for APAD:** wording of the greeting and disclaimer, which documents are public, retention, whether to offer the
  chatbot in more languages, and a red-team test of the public prompt before go-live.

## Security and privacy checklist

- [x] Model server reachable from the API only; bearer key (`Llm:KunciApi`).
- [x] PII masking before the model (IC, phone, e-mail), on by default.
- [x] Incident data excludes driver identity; complaint text fenced and declared untrusted in the prompt.
- [x] No tools or function calling: the model cannot read or change PMHS data beyond what each feature sends.
- [x] Every call logged with counts and timings only; admin changes in the audit trail.
- [x] Per-user limits per minute and per day; main switch to turn all AI off.
- [ ] APAD to confirm: allowed roles, retention periods, model licence, and whether answers may be shown to operators.
- [ ] Red-team the prompts in Bahasa Melayu before go-live (prompt injection through complaints and documents).
