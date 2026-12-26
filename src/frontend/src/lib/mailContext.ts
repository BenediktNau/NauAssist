import { createContext, useContext } from "react";
import { saveDraft, type DraftContent, type FolderKind, type FoundRecipient, type MailRef, type NauDraft, type RuleFields } from "@/api/mail";
import type { ComposerContent } from "@/lib/mailText";

export interface FolderSelection {
  /** Logischer Name (inbox, sent …), Ordnerpfad oder eine der eigenen Ansichten. */
  path: string;
  label: string;
  kind: FolderKind | "waiting" | "rules" | null;
  /** Nur bei eigenen Ordnern: sie gehören immer zu einem Postfach. */
  accountId: number | null;
}

export const INBOX: FolderSelection = { path: "inbox", label: "Posteingang", kind: "inbox", accountId: null };

export interface LocalFile {
  fileName: string;
  contentType: string;
  base64: string;
  size: number;
}

/**
 * Speichert einen Entwurf, immer nacheinander, damit aus einem nicht zwei werden. Lebt so lange wie
 * der offene Entwurf, auch wenn der Editor zwischendurch ab- und wieder anmontiert wird.
 */
export class DraftSession {
  id: number | null;
  private queue: Promise<unknown> = Promise.resolve();

  constructor(id: number | null) {
    this.id = id;
  }

  save(content: DraftContent): Promise<void> {
    const run = this.queue.then(async () => {
      this.id = (await saveDraft(this.id, content)).id;
    });
    this.queue = run.catch(() => undefined);
    return run;
  }

  /** Wartet auf laufendes Speichern und liefert die Nummer des Entwurfs. */
  async settled(): Promise<number | null> {
    await this.queue;
    return this.id;
  }
}

export interface ComposerInit {
  key: number;
  session: DraftSession;
  content: ComposerContent;
  files: LocalFile[];
  /** Anhänge, die schon am Server liegen (zurückgeholter Versand). */
  storedFiles: string[];
  /** Antwort direkt unter der offenen Mail (Desktop). */
  inline: boolean;
  /** Von Nau aus dem Chat heraus begonnen: noch nicht gespeichert, ggf. mit gefundenem Empfänger. */
  byNau?: { recipient: FoundRecipient | null };
}

/** Zugriff von außen (Schnellchat) auf den offenen Editor. */
export interface ComposerHandle {
  read: () => { to: string; subject: string; body: string };
  apply: (draft: NauDraft) => void;
}

export interface RuleEdit {
  id: number | null;
  fields: RuleFields;
  /** Vorschlag von Nau, der mit dem Speichern erledigt ist. */
  proposalId?: number;
  byNau?: boolean;
  /** Regel mit dem Speichern an- oder ausschalten. */
  enabled?: boolean;
  applyToExisting?: boolean;
}

export interface MailState {
  /** Gewähltes Postfach; null = alle. */
  scope: number | null;
  setScope: (id: number | null) => void;
  folder: FolderSelection;
  setFolder: (f: FolderSelection) => void;
  openMail: MailRef | null;
  setOpenMail: (m: MailRef | null) => void;
  composer: ComposerInit | null;
  openComposer: (init: Pick<ComposerInit, "content" | "inline"> & Partial<Pick<ComposerInit, "files" | "storedFiles" | "byNau">> & { id?: number | null }) => void;
  /** Merkt sich den Stand, wenn der Editor (Seitenwechsel, andere Mail) aus dem Bild verschwindet. */
  stashComposer: (key: number, change: Partial<Pick<ComposerInit, "content" | "files" | "storedFiles" | "inline">>) => void;
  closeComposer: () => void;
  /** Der offene Editor, falls einer da ist. */
  getComposer: () => ComposerHandle | null;
  /** Meldet den Editor an; liefert die Abmeldung. */
  registerComposer: (handle: ComposerHandle) => () => void;
  ruleEdit: RuleEdit | null;
  editRule: (r: RuleEdit | null) => void;
}

export const MailContext = createContext<MailState | null>(null);

export function useMailState(): MailState {
  const state = useContext(MailContext);
  if (!state) throw new Error("MailContext fehlt");
  return state;
}
