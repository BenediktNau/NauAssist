# LLM-Settings pro User Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans. Steps use checkbox (`- [ ]`) syntax.

**Goal:** LLM-/Ollama-Settings pro User mit globalem Fallback.
**Architecture:** Nur `AppSettingsRepository` ändert sich; Lesen = global überlagert mit User-Zeilen, Schreiben = `user_settings`.
**Tech Stack:** .NET, EF Core, xUnit, AwesomeAssertions.
**Spec:** `docs/superpowers/specs/2026-12-18-per-user-llm-settings-design.md`

## Global Constraints
- Keys unverändert: `llm.ollama.model`, `llm.system_prompt`, `ollama.host`, `ollama.api_key`, `ollama.num_ctx`, `ollama.temperature`.
- Globaler API-Key nur, wenn der User keine eigene `ollama.host`-Zeile hat.

## Review Focus
- User hat eigenen Host, keinen Key → Key ist `null`, nicht der globale.
- User hat nur Key gesetzt (Host leer/fehlt) → per SetOllamaAsync nicht möglich (schreibt immer beide); kein Sonderfall.
- Hintergrund-Jobs (Scheduler setzt User) lesen die Settings dieses Users.
- Bestehender Single-User ohne Auth (`DefaultUser`) liest weiterhin die globalen Werte.
- Leerer System-Prompt des Users (`""`) überschreibt einen globalen Prompt → null (Standard-Prompt).

---

### Task 1: Per-User-Lesen/Schreiben in AppSettingsRepository

**Files:**
- Modify: `src/Backend/Features/Settings/AppSettingsRepository.cs` (GetLlmAsync, SetLlmAsync, GetOllamaAsync, SetOllamaAsync)
- Test: `src/Backend.Tests/Features/Infrastructure/Auth/GlobalDataIsolationTests.cs`

- [ ] **Step 1:** Tests: `LlmSettings_SindProUserGetrennt_MitGlobalemFallback`, `OllamaSettings_SindProUserGetrennt_MitGlobalemFallback`, `OllamaApiKey_GehtNieAnFremdenHost`, `OllamaApiKey_GlobalerKeyFuerGlobalenHost`.
- [ ] **Step 2:** `dotnet test --filter GlobalDataIsolationTests` → neue Tests FAIL.
- [ ] **Step 3:** Privater Helfer `ReadWithUserOverrideAsync(ct, keys)` → `(Dictionary<string,string> Merged, HashSet<string> UserKeys)`; Kalender nutzt ihn ebenfalls. Get/Set wie Spec.
- [ ] **Step 4:** `dotnet test` (ganze Suite) → PASS.
- [ ] **Step 5:** Commit.
