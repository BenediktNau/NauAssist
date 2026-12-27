import { SectionHead } from "@/components/settings/SectionHead";
import { useQueryClient } from "@tanstack/react-query";
import { queryKeys } from "@/hooks/queries";
import { useEffect, useRef, useState } from "react";
import {
  createWhatsAppAccount,
  deleteSourceAccount,
  deleteWhatsAppSession,
  getWhatsAppSession,
  listSourceAccounts,
  listWhatsAppChats,
  listWhatsAppChatsForAccount,
  requestWhatsAppPairingCode,
  resolveWhatsAppChat,
  startWhatsAppSession,
  updateSourceAccount,
  type SourceAccountDto,
  type WhatsAppChatDto,
  type WhatsAppResolveDto,
  type WhatsAppSessionStatusDto,
} from "@/api/source-accounts";
import { isMobileViewport } from "@/hooks/useIsMobile";
import { pendingPairing } from "@/lib/pendingPairing";

interface WhatsAppSectionProps {
  anchor: string;
}

export function WhatsAppSection({ anchor }: WhatsAppSectionProps) {
  const queryClient = useQueryClient();
  const [accounts, setAccounts] = useState<SourceAccountDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // Lädt das Handy die App beim Wechsel zu WhatsApp neu, geht die Kopplung hier weiter.
  const [adding, setAdding] = useState(() => pendingPairing.get() !== null);

  const reload = async () => {
    setLoading(true);
    setError(null);
    try {
      setAccounts(await listSourceAccounts("whatsapp"));
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void reload();
  }, []);

  // Einrichtungsstatus (Assistent, Chat-Sperre) hängt an den Konten.
  useEffect(() => {
    void queryClient.invalidateQueries({ queryKey: queryKeys.setupStatus });
  }, [accounts, queryClient]);

  return (
    <div id={anchor}>
      <SectionHead label="WhatsApp" title="WhatsApp-Nummer." />
      <p className="mb-4 max-w-[640px] font-sans text-sm leading-relaxed text-nau-fg-dim">
        Verbinde eine WhatsApp-Nummer per Code oder QR-Scan. Der Agent liest die freigegebenen
        Chats, schlägt passende Termin-Slots vor und kann sie durchsuchen, wenn du im Chat
        danach fragst. Inoffizielle Anbindung &mdash; nutze
        besser eine <strong>Zweitnummer</strong>, nicht deine private Hauptnummer.
      </p>

      {error && (
        <div className="mb-4 rounded-xl border border-nau-danger bg-white/[0.02] px-4 py-3 font-mono text-[11px] tracking-mono text-nau-danger">
          // {error}
        </div>
      )}

      {loading && accounts.length === 0 ? (
        <div className="rounded-xl border border-dashed border-nau-line px-4 py-6 text-center font-mono text-[11px] tracking-mono-wide text-nau-fg-dim">
          // LADE ACCOUNTS …
        </div>
      ) : (
        <ul className="flex flex-col gap-3">
          {accounts.map((a) => (
            <WaAccountCard key={a.id} account={a} onChanged={reload} />
          ))}
        </ul>
      )}

      <div className="mt-5">
        {adding ? (
          <AddWhatsAppForm
            onCreated={async () => {
              setAdding(false);
              await reload();
            }}
            onCancel={() => setAdding(false)}
          />
        ) : (
          <button
            type="button"
            onClick={() => setAdding(true)}
            className="min-h-11 cursor-pointer rounded-xl border border-nau-line bg-transparent px-4 py-2.5 font-mono text-[11px] tracking-mono-wide text-nau-fg transition-colors hover:border-nau-accent hover:text-nau-accent"
          >
            + NUMMER VERBINDEN
          </button>
        )}
      </div>
    </div>
  );
}


interface WaAccountCardProps {
  account: SourceAccountDto;
  onChanged: () => Promise<void>;
}

function WaAccountCard({ account, onChanged }: WaAccountCardProps) {
  const [chats, setChats] = useState<WhatsAppChatDto[] | null>(null);
  const [draftAllowlist, setDraftAllowlist] = useState<string[]>(account.allowlist);
  const [loadingChats, setLoadingChats] = useState(false);
  const [savingAllowlist, setSavingAllowlist] = useState(false);
  const [expanded, setExpanded] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [phoneInput, setPhoneInput] = useState("");
  const [resolving, setResolving] = useState(false);

  useEffect(() => setDraftAllowlist(account.allowlist), [account.allowlist]);

  const loadChats = async () => {
    setLoadingChats(true);
    setError(null);
    try {
      setChats(await listWhatsAppChatsForAccount(account.id));
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setLoadingChats(false);
    }
  };

  const toggle = (chatId: string) =>
    setDraftAllowlist((prev) =>
      prev.includes(chatId) ? prev.filter((c) => c !== chatId) : [...prev, chatId],
    );

  const addByPhone = async () => {
    const sessionId = account.credentials.sessionId;
    if (!sessionId || !phoneInput.trim()) return;
    setResolving(true);
    setError(null);
    try {
      const r: WhatsAppResolveDto = await resolveWhatsAppChat(sessionId, phoneInput.trim());
      if (!r.exists) { setError("Nummer hat kein WhatsApp."); return; }
      setChats((prev) => {
        const next = prev ? [...prev] : [];
        if (!next.some((c) => c.chatId === r.chatId)) {
          next.push({ chatId: r.chatId, name: phoneInput.trim() });
        }
        return next;
      });
      setDraftAllowlist((prev) => {
        const add = [r.chatId, r.lid].filter((x): x is string => !!x && !prev.includes(x));
        return add.length ? [...prev, ...add] : prev;
      });
      setPhoneInput("");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setResolving(false);
    }
  };

  const saveAllowlist = async () => {
    setSavingAllowlist(true);
    setError(null);
    try {
      await updateSourceAccount(account.id, { allowlist: draftAllowlist });
      await onChanged();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setSavingAllowlist(false);
    }
  };

  const toggleEnabled = async () => {
    setError(null);
    try {
      await updateSourceAccount(account.id, { enabled: !account.enabled });
      await onChanged();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const remove = async () => {
    if (!confirm(`Account "${account.displayName}" wirklich löschen?`)) return;
    setError(null);
    try {
      const sessionId = account.credentials.sessionId;
      // Erst Session + gespeicherte Nachrichten: schlägt das fehl, bleibt das Konto für einen
      // neuen Versuch stehen, statt die Nachrichten unerreichbar im Dienst zurückzulassen.
      if (sessionId) {
        try {
          await deleteWhatsAppSession(sessionId);
        } catch {
          setError("WhatsApp-Dienst nicht erreichbar — nichts gelöscht. Bitte später erneut versuchen.");
          return;
        }
      }
      await deleteSourceAccount(account.id);
      await onChanged();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const dirty =
    draftAllowlist.length !== account.allowlist.length ||
    draftAllowlist.some((c) => !account.allowlist.includes(c));

  return (
    <li className="rounded-xl border border-nau-line bg-white/[0.02] p-4">
      <div className="flex flex-wrap items-baseline gap-x-4 gap-y-1">
        <span className="font-sans text-base font-medium text-nau-fg">{account.displayName}</span>
        <span className="font-mono text-[11px] tracking-mono text-nau-fg-dim">
          {account.credentials.phoneLabel ?? "—"}
        </span>
        <span
          className={
            "ml-auto font-mono text-[10px] tracking-mono-wide " +
            (account.enabled ? "text-nau-accent" : "text-nau-fg-dim")
          }
        >
          {account.enabled ? "AKTIV" : "DEAKTIVIERT"}
        </span>
      </div>

      <div className="mt-2 font-mono text-[11px] tracking-mono text-nau-fg-dim">
        // {account.allowlist.filter((c) => !c.endsWith("@lid")).length} Chat(s) freigegeben
      </div>

      <div className="mt-3 flex flex-wrap gap-2">
        <button
          type="button"
          onClick={() => setExpanded((v) => !v)}
          className="min-h-10 cursor-pointer rounded-xl border border-nau-line bg-transparent px-3 py-2 font-mono text-[11px] tracking-mono-wide text-nau-fg transition-colors hover:border-nau-accent hover:text-nau-accent"
        >
          {expanded ? "SCHLIESSEN" : "CHATS VERWALTEN"}
        </button>
        <button
          type="button"
          onClick={toggleEnabled}
          className="min-h-10 cursor-pointer rounded-xl border border-nau-line bg-transparent px-3 py-2 font-mono text-[11px] tracking-mono-wide text-nau-fg-dim transition-colors hover:border-nau-accent hover:text-nau-accent"
        >
          {account.enabled ? "DEAKTIVIEREN" : "AKTIVIEREN"}
        </button>
        <button
          type="button"
          onClick={remove}
          className="min-h-10 cursor-pointer rounded-xl border border-nau-line bg-transparent px-3 py-2 font-mono text-[11px] tracking-mono-wide text-nau-fg-dim transition-colors hover:border-nau-danger hover:text-nau-danger"
        >
          LÖSCHEN
        </button>
      </div>

      {error && (
        <div className="mt-3 font-mono text-[11px] tracking-mono text-nau-danger">// {error}</div>
      )}

      {expanded && (
        <div className="mt-4 border-t border-nau-line pt-3">
          <div className="mb-3 flex items-center gap-2">
            <input
              type="text"
              inputMode="tel"
              value={phoneInput}
              onChange={(e) => setPhoneInput(e.target.value)}
              placeholder="Nummer, z. B. 4915112345678"
              className="min-h-10 flex-1 rounded-xl border border-nau-line bg-transparent px-3 py-2 font-mono text-[11px] tracking-mono text-nau-fg"
            />
            <button
              type="button"
              onClick={addByPhone}
              disabled={resolving || !phoneInput.trim()}
              className="min-h-10 cursor-pointer rounded-xl border border-nau-line bg-transparent px-3 py-2 font-mono text-[11px] tracking-mono-wide text-nau-fg transition-colors hover:border-nau-accent hover:text-nau-accent disabled:opacity-50"
            >
              {resolving ? "PRÜFE …" : "HINZUFÜGEN"}
            </button>
          </div>
          <div className="flex items-center gap-3">
            <button
              type="button"
              onClick={loadChats}
              disabled={loadingChats}
              className="min-h-10 cursor-pointer rounded-xl border border-nau-line bg-transparent px-3 py-2 font-mono text-[11px] tracking-mono-wide text-nau-fg transition-colors hover:border-nau-accent hover:text-nau-accent disabled:opacity-50"
            >
              {loadingChats ? "LADE …" : chats === null ? "CHATS LADEN" : "AKTUALISIEREN"}
            </button>
            {dirty && (
              <button
                type="button"
                onClick={saveAllowlist}
                disabled={savingAllowlist}
                className="min-h-10 cursor-pointer border-none bg-nau-accent px-3 py-2 font-mono text-[11px] tracking-mono-wide text-nau-bg disabled:opacity-50"
              >
                {savingAllowlist ? "SPEICHERE …" : "ALLOWLIST SPEICHERN"}
              </button>
            )}
          </div>

          {chats && chats.length > 0 && (
            <ul className="mt-3 flex flex-col gap-1.5">
              {chats.map((c) => {
                const active = draftAllowlist.includes(c.chatId);
                return (
                  <li key={c.chatId}>
                    <label className="flex cursor-pointer items-start gap-3 py-1">
                      <input
                        type="checkbox"
                        checked={active}
                        onChange={() => toggle(c.chatId)}
                        className="mt-1 cursor-pointer"
                      />
                      <span className="flex flex-col">
                        <span className="font-sans text-sm text-nau-fg">{c.name || c.chatId}</span>
                        <span className="font-mono text-[10px] tracking-mono text-nau-fg-dim">
                          {c.chatId}
                        </span>
                      </span>
                    </label>
                  </li>
                );
              })}
            </ul>
          )}

          {chats && chats.length === 0 && (
            <div className="mt-3 font-mono text-[11px] tracking-mono text-nau-fg-dim">
              // Keine Chats gefunden. Schreib der Nummer einmal, dann neu laden.
            </div>
          )}
        </div>
      )}
    </li>
  );
}

interface AddWhatsAppFormProps {
  onCreated: () => Promise<void>;
  onCancel: () => void;
}

function AddWhatsAppForm({ onCreated, onCancel }: AddWhatsAppFormProps) {
  const [connected, setConnected] = useState(false);
  // Am Handy kann man den QR-Code des eigenen Bildschirms nicht scannen.
  const [method, setMethod] = useState<"code" | "qr">(() => (isMobileViewport() ? "code" : "qr"));
  const [ownNumber, setOwnNumber] = useState("");
  const [pairing, setPairing] = useState<{ code: string; phone: string } | null>(null);
  const [expired, setExpired] = useState(false);
  const [linking, setLinking] = useState(false);
  /** Solange offen ist, ob die alte Kopplung weitergeht, darf keine neue beginnen. */
  const [restoring, setRestoring] = useState(() => pendingPairing.get() !== null);
  const [sessionId, setSessionId] = useState<string | null>(null);
  const [qr, setQr] = useState<string | null>(null);
  const [phone, setPhone] = useState<string | null>(null);
  const [chats, setChats] = useState<WhatsAppChatDto[] | null>(null);
  const [allowlist, setAllowlist] = useState<string[]>([]);
  const [displayName, setDisplayName] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [phoneInput, setPhoneInput] = useState("");
  const [resolving, setResolving] = useState(false);

  const pollRef = useRef<number | null>(null);
  const savedRef = useRef(false);
  /** Abfragen, die vor dem neuesten Code losliefen, wissen noch nichts von ihm. */
  const codeSinceRef = useRef(0);
  const sessionIdRef = useRef<string | null>(null);

  const stopPoll = () => {
    if (pollRef.current !== null) {
      window.clearInterval(pollRef.current);
      pollRef.current = null;
    }
  };

  // sessionId in einer Ref spiegeln, damit der Unmount-Cleanup unten die aktuelle ID
  // kennt, ohne selbst von [sessionId] abzuhängen.
  useEffect(() => {
    sessionIdRef.current = sessionId;
  }, [sessionId]);

  // NUR beim Verlassen der Komponente: laufenden Poll stoppen und eine angefangene,
  // ungespeicherte Session im Sidecar verwerfen. Wichtig: Dependency-Array []! Hinge
  // der Effekt an [sessionId], liefe sein Cleanup bei jedem setSessionId() — und würde
  // den in connect() gerade gestarteten QR-Poll sofort wieder abräumen (→ "WARTE AUF QR").
  useEffect(() => {
    return () => {
      stopPoll();
      if (sessionIdRef.current && !savedRef.current) {
        pendingPairing.clear();
        void deleteWhatsAppSession(sessionIdRef.current).catch(() => {});
      }
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const applyStatus = async (id: string, status: WhatsAppSessionStatusDto, asked: number) => {
    setQr(status.qr);
    setLinking(status.linking);
    if (status.state === "connected") {
      stopPoll();
      setPhone(status.phone);
      setConnected(true);
      setError(null);
      setChats(await listWhatsAppChats(id));
    } else if (status.state === "loggedOut") {
      stopPoll();
      setPairing(null);
      setSessionId(null);
      pendingPairing.clear();
      void deleteWhatsAppSession(id).catch(() => {});
      setError("WhatsApp hat die Verbindung abgelehnt. Bitte versuche es noch einmal.");
    } else if (asked >= codeSinceRef.current && !status.linking) {
      const code = status.pairingCode;
      setPairing((prev) => {
        if (prev && !code) setExpired(true);
        return code ? { code, phone: status.pairingPhone ?? prev?.phone ?? "" } : null;
      });
    }
  };

  const startPoll = (id: string) => {
    stopPoll();
    pollRef.current = window.setInterval(async () => {
      const asked = Date.now();
      try {
        const status = await getWhatsAppSession(id);
        if (status) await applyStatus(id, status, asked);
      } catch {
        // transient — nächster Tick versucht es erneut
      }
    }, 2000);
  };

  // Nach einem Neuladen: angefangene Kopplung wieder aufnehmen. Gerade beim Zurückwechseln aus
  // WhatsApp fehlt oft kurz das Netz — verworfen wird sie nur, wenn es sie nicht mehr gibt.
  useEffect(() => {
    const id = pendingPairing.get();
    if (!id) return;
    let gone = false;
    let retry: number | undefined;
    const resume = async () => {
      let status: WhatsAppSessionStatusDto | null;
      try {
        status = await getWhatsAppSession(id);
      } catch {
        if (!gone) retry = window.setTimeout(() => void resume(), 2000);
        return;
      }
      if (gone) return;
      setRestoring(false);
      if (!status) {
        pendingPairing.clear();
        return;
      }
      if (status.pairingCode) setMethod("code");
      setSessionId(id);
      startPoll(id);
      await applyStatus(id, status, Date.now()).catch(() => {});
    };
    void resume();
    return () => {
      gone = true;
      window.clearTimeout(retry);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const cancel = () => {
    const id = restoring ? pendingPairing.get() : null;
    if (id) {
      pendingPairing.clear();
      void deleteWhatsAppSession(id).catch(() => {});
    }
    onCancel();
  };

  const ensureSession = async () => {
    if (sessionId) return sessionId;
    const s = await startWhatsAppSession();
    pendingPairing.set(s.sessionId);
    setSessionId(s.sessionId);
    startPoll(s.sessionId);
    return s.sessionId;
  };

  const run = async (work: () => Promise<unknown>) => {
    setBusy(true);
    setError(null);
    try {
      await work();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  const connect = () => run(ensureSession);
  const requestCode = () =>
    run(async () => {
      const next = await requestWhatsAppPairingCode(await ensureSession(), ownNumber || pairing?.phone || "");
      codeSinceRef.current = Date.now();
      setExpired(false);
      setPairing(next);
    });

  const toggle = (chatId: string) =>
    setAllowlist((prev) =>
      prev.includes(chatId) ? prev.filter((c) => c !== chatId) : [...prev, chatId],
    );

  const addByPhone = async () => {
    if (!sessionId || !phoneInput.trim()) return;
    setResolving(true);
    setError(null);
    try {
      const r: WhatsAppResolveDto = await resolveWhatsAppChat(sessionId, phoneInput.trim());
      if (!r.exists) { setError("Nummer hat kein WhatsApp."); return; }
      setChats((prev) => {
        const next = prev ? [...prev] : [];
        if (!next.some((c) => c.chatId === r.chatId)) {
          next.push({ chatId: r.chatId, name: phoneInput.trim() });
        }
        return next;
      });
      setAllowlist((prev) => {
        const add = [r.chatId, r.lid].filter((x): x is string => !!x && !prev.includes(x));
        return add.length ? [...prev, ...add] : prev;
      });
      setPhoneInput("");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setResolving(false);
    }
  };

  const save = async () => {
    if (!sessionId) return;
    setBusy(true);
    setError(null);
    try {
      await createWhatsAppAccount(
        displayName.trim() || phone || "WhatsApp",
        { sessionId, phoneLabel: phone ?? "" },
        allowlist,
      );
      savedRef.current = true;
      pendingPairing.clear();
      await onCreated();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="rounded-xl border border-nau-line bg-white/[0.02] p-4">
      <div className="mb-3 font-mono text-[11px] tracking-mono-wide text-nau-fg-dim">
        // NEUE WHATSAPP-NUMMER
      </div>

      {restoring && (
        <div role="status" className="flex items-center gap-2.5 font-sans text-sm text-nau-fg">
          <span className="nau-pulse-dot" /> Deine Kopplung wird fortgesetzt …
        </div>
      )}

      {!connected && linking && (
        <div role="status" className="flex items-center gap-2.5 font-sans text-sm text-nau-fg">
          <span className="nau-pulse-dot" /> Gekoppelt. WhatsApp verbindet sich …
        </div>
      )}

      {!restoring && !connected && !linking && method === "code" && (
        <div className="flex flex-col items-start gap-4 font-sans text-sm text-nau-fg">
          {pairing ? (
            <PairingCode {...pairing} />
          ) : (
            <form
              className="flex w-full flex-col gap-3"
              onSubmit={(e) => {
                e.preventDefault();
                void requestCode();
              }}
            >
              {expired && <p className="text-nau-fg-dim">Der Code ist abgelaufen. Hol dir einen neuen.</p>}
              <label className="flex flex-col gap-1.5">
                Deine WhatsApp-Nummer
                <input
                  type="tel"
                  autoComplete="tel"
                  value={ownNumber}
                  onChange={(e) => setOwnNumber(e.target.value)}
                  placeholder="+49 151 23456789"
                  className="min-h-11 w-full rounded-xl border border-nau-line bg-white/[0.03] px-3.5 py-3 text-base text-nau-fg lg:max-w-[360px]"
                />
              </label>
              <button
                type="submit"
                disabled={busy || !ownNumber.trim()}
                className="min-h-11 cursor-pointer self-start rounded-xl border-none bg-nau-accent px-4 py-2.5 font-semibold text-nau-bg disabled:opacity-40"
              >
                {busy ? "Code wird geholt …" : "Code holen"}
              </button>
            </form>
          )}
          <SwitchMethod disabled={busy} onClick={() => { setMethod("qr"); void connect(); }}>Lieber QR-Code scannen</SwitchMethod>
        </div>
      )}

      {!restoring && !connected && !linking && method === "qr" && (
        <div className="flex flex-col items-start gap-3 font-sans text-sm text-nau-fg">
          {sessionId ? (
            <>
              <p>Scanne den Code in WhatsApp unter „Verknüpfte Geräte“ → „Gerät hinzufügen“.</p>
              {qr ? (
                <img
                  src={qr}
                  alt="WhatsApp QR-Code"
                  className="h-56 w-56 rounded-xl border border-nau-line bg-white p-2"
                />
              ) : (
                <div className="flex h-56 w-56 items-center justify-center rounded-xl border border-dashed border-nau-line text-nau-fg-dim">
                  Warte auf den QR-Code …
                </div>
              )}
            </>
          ) : (
            <button
              type="button"
              onClick={connect}
              disabled={busy}
              className="min-h-11 cursor-pointer rounded-xl border-none bg-nau-accent px-4 py-2.5 font-semibold text-nau-bg disabled:opacity-40"
            >
              {busy ? "Startet …" : "QR-Code anzeigen"}
            </button>
          )}
          <SwitchMethod onClick={() => setMethod("code")}>WhatsApp ist auf diesem Gerät? Mit Code koppeln</SwitchMethod>
        </div>
      )}

      {connected && (
        <div className="flex flex-col gap-3">
          <div className="font-mono text-[11px] tracking-mono text-nau-accent">
            VERBUNDEN {phone ? `· ${phone}` : ""}
          </div>
          <FormRow label="Anzeigename">
            <input
              value={displayName}
              onChange={(e) => setDisplayName(e.target.value)}
              placeholder="z.B. Agent-Nummer"
              className="min-h-11 w-full rounded-xl border border-nau-line bg-white/[0.03] px-3.5 py-3 font-sans text-sm text-nau-fg lg:max-w-[360px]"
            />
          </FormRow>

          <div className="border-t border-nau-line pt-3">
            <div className="mb-2 font-mono text-[11px] tracking-mono-wide text-nau-fg-dim">
              // CHATS ({chats?.length ?? 0}) — wähle, was der Agent beobachten darf
            </div>
            <div className="mb-3 flex items-center gap-2">
              <input
                type="text"
                inputMode="tel"
                value={phoneInput}
                onChange={(e) => setPhoneInput(e.target.value)}
                placeholder="Nummer, z. B. 4915112345678"
                className="min-h-10 flex-1 rounded-xl border border-nau-line bg-transparent px-3 py-2 font-mono text-[11px] tracking-mono text-nau-fg"
              />
              <button
                type="button"
                onClick={addByPhone}
                disabled={resolving || !phoneInput.trim()}
                className="min-h-10 cursor-pointer rounded-xl border border-nau-line bg-transparent px-3 py-2 font-mono text-[11px] tracking-mono-wide text-nau-fg transition-colors hover:border-nau-accent hover:text-nau-accent disabled:opacity-50"
              >
                {resolving ? "PRÜFE …" : "HINZUFÜGEN"}
              </button>
            </div>
            {chats && chats.length > 0 ? (
              <ul className="flex flex-col gap-1.5">
                {chats.map((c) => (
                  <li key={c.chatId}>
                    <label className="flex cursor-pointer items-start gap-3 py-1">
                      <input
                        type="checkbox"
                        checked={allowlist.includes(c.chatId)}
                        onChange={() => toggle(c.chatId)}
                        className="mt-1 cursor-pointer"
                      />
                      <span className="flex flex-col">
                        <span className="font-sans text-sm text-nau-fg">{c.name || c.chatId}</span>
                        <span className="font-mono text-[10px] tracking-mono text-nau-fg-dim">
                          {c.chatId}
                        </span>
                      </span>
                    </label>
                  </li>
                ))}
              </ul>
            ) : (
              <div className="font-mono text-[11px] tracking-mono text-nau-fg-dim">
                // Noch keine Chats sichtbar. Schreib der Nummer einmal — sie erscheinen
                dann automatisch (du kannst auch ohne Auswahl speichern und später ergänzen).
              </div>
            )}
          </div>
        </div>
      )}

      <div className="mt-4 flex flex-wrap gap-2">
        {connected && (
          <button
            type="button"
            onClick={save}
            disabled={busy}
            className="min-h-11 cursor-pointer border-none bg-nau-accent px-4 py-2.5 font-mono text-[11px] tracking-mono-wide text-nau-bg disabled:opacity-40"
          >
            {busy ? "SPEICHERE …" : "SPEICHERN"}
          </button>
        )}
        <button
          type="button"
          onClick={cancel}
          className="min-h-11 cursor-pointer rounded-xl border border-nau-line bg-transparent px-4 py-2.5 font-mono text-[11px] tracking-mono-wide text-nau-fg-dim transition-colors hover:text-nau-fg"
        >
          ABBRECHEN
        </button>
      </div>

      {error && (
        <div className="mt-3 font-mono text-[11px] tracking-mono text-nau-danger">// {error}</div>
      )}
    </div>
  );
}

function SwitchMethod({ onClick, disabled, children }: { onClick: () => void; disabled?: boolean; children: React.ReactNode }) {
  return (
    <button
      type="button"
      onClick={onClick}
      disabled={disabled}
      className="min-h-11 cursor-pointer text-left text-nau-fg-dim underline underline-offset-4 hover:text-nau-fg disabled:opacity-40"
    >
      {children}
    </button>
  );
}

function PairingCode({ code, phone }: { code: string; phone: string }) {
  const [copied, setCopied] = useState(false);
  const copy = () =>
    navigator.clipboard?.writeText(code).then(
      () => setCopied(true),
      () => {},
    );
  return (
    <div className="flex w-full flex-col items-start gap-3">
      <p className="text-nau-fg-dim">Dein Code für +{phone}</p>
      <div className="flex flex-wrap items-center gap-3">
        <output aria-label="Kopplungscode" className="select-all font-mono text-[28px] font-bold tracking-[0.12em] text-nau-accent">
          {code.slice(0, 4)}-{code.slice(4)}
        </output>
        <button
          type="button"
          onClick={() => void copy()}
          className="min-h-11 cursor-pointer rounded-xl border border-nau-line px-4 text-nau-fg hover:border-nau-accent"
        >
          {copied ? "Kopiert" : "Kopieren"}
        </button>
      </div>
      <ol className="flex list-decimal flex-col gap-1.5 pl-5 leading-relaxed">
        <li>Öffne WhatsApp und dort „Verknüpfte Geräte“ (iPhone: unter Einstellungen, Android: im Menü ⋮).</li>
        <li>Tippe auf „Gerät hinzufügen“.</li>
        <li>Statt zu scannen, tippe auf „Mit Telefonnummer verknüpfen“.</li>
        <li>Gib den Code ein und komm hierher zurück.</li>
      </ol>
      <p className="text-nau-fg-dim">
        Oft schickt WhatsApp auch gleich eine Mitteilung, die direkt zur Eingabe führt. Der Code gilt etwa zwei Minuten.
      </p>
    </div>
  );
}

function FormRow({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <label className="flex flex-col gap-1">
      <span className="font-mono text-[11px] tracking-mono text-nau-fg-dim">{label}</span>
      {children}
    </label>
  );
}
