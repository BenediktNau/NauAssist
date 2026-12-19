# Einrichtungs-Assistent (PR 3) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Neue Nutzer werden über `/einrichtung` (In-App-Seite `setup`) durch Modell (Pflicht) → Kalender → Mail → WhatsApp → Fertig geführt.

**Architecture:** Eine Vollbild-Seite `SetupWizardPage` wie die Einstellungen. Sie bettet die bestehenden Bereiche ein (`LlmSection`, `CalendarSection` aus `SettingsPage.tsx` als benannte Exporte, `ImapSection`, `WhatsAppSection`). Sie speichert keinen eigenen Zustand: Erledigt-Häkchen kommen aus `GET /api/setup/status`, das bei jedem Schrittwechsel neu geladen wird.

**Tech Stack:** React 19 + TanStack Query + Tailwind; .NET Minimal API.

**Spec:** `docs/superpowers/specs/2026-12-18-onboarding-providers-design.md` (Abschnitt 6, Teile von 5).

## Global Constraints

- Schritt ① „Weiter“ erst, wenn `llmConfigured` true ist (Test + Speichern + Modell gewählt).
- Schritt ③ gilt als erledigt, wenn `mailConfigured` (z. B. durch Mailcow in ②).
- Schritt ④ nur, wenn `capabilities.whatsApp`; sonst Hinweis „nicht verfügbar“ und überspringbar.
- Keine automatische Umleitung; Einstieg über Chat-Sperre („MODELL EINRICHTEN →“) und Link in den Einstellungen.
- Design wie PR #192: `rounded-xl`, `.nau-glass`, `.nau-page-scroll`, Mono-Labels `//`, `nau-accent`, `SectionHead`.
- Commits: nur Subject-Line.

## Review Focus

1. Nutzer ohne Modell klickt in der Chat-Sperre auf den Knopf → landet in Schritt ①, nicht in den Einstellungen.
2. Mailcow in Schritt ② → Schritt ③ zeigt „erledigt“ ohne Neuladen der Seite.
3. Browser-Zurück aus dem Assistenten führt zurück zum Chat (History-State wie bei den anderen Seiten).
4. Instanz ohne WhatsApp-Sidecar → Schritt ④ bricht nicht, sondern ist überspringbar.
5. Mobile Ansicht: Schrittleiste umbricht/scrollt, Knöpfe ≥ 44 px.

---

### Task 1: Setup-Status um WhatsApp erweitern

**Files:** Modify `src/Backend/Endpoints/SetupEndpoints.cs`; Test `src/Backend.Tests/Endpoints/MailcowSetupTests.cs` (bzw. eigener Test).

- Produces: `GET /api/setup/status` → zusätzlich `whatsAppConnected` (mind. ein aktives `whatsapp`-Quellkonto des Nutzers).
- [ ] Test `SetupStatus_WhatsApp_NachKonto` RED → GREEN, ganze Suite, Commit `feat(setup): WhatsApp im Einrichtungsstatus`.

### Task 2: Assistent im Frontend

**Files:** Create `src/frontend/src/components/pages/SetupWizardPage.tsx`; Modify `src/frontend/src/App.tsx` (`AppPage` + `"setup"`), `src/frontend/src/components/pages/SettingsPage.tsx` (Exporte, Link „EINRICHTUNGS-ASSISTENT“), `src/frontend/src/components/ChatView.tsx` (Knopf → `setup`), `src/frontend/src/api/setup.ts` (`whatsAppConnected`).

- [ ] `npm run build` grün, `npm run lint` ≤ 17, im Browser durchklicken (Vite-Dev gegen Backend ohne Auth), Commit `feat(frontend): Einrichtungs-Assistent`.

### Task 3: Doku

- [ ] README Ersteinrichtung verweist auf den Assistenten. Commit `docs: Einrichtungs-Assistent`.
