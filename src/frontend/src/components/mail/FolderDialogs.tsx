import { useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { createMailFolder, deleteMailFolder, renameMailFolder, type MailFolder } from "@/api/mail";
import { Btn, Dialog, inputClass } from "@/components/nau/ui";
import { mailKeys } from "@/hooks/useMail";
import { errorText, useToast } from "@/lib/toastContext";

export interface FolderTarget {
  accountId: number;
  folder: MailFolder;
  /** Gesetzt, wenn der Mailserver den Ordner für diese Adresse selbst angelegt hat. */
  plusAddress: string | null;
}

/** Führt eine Ordner-Aktion aus, lädt die Mail-Ansicht neu und meldet das Ergebnis. */
function useFolderAction(onClose: () => void) {
  const [busy, setBusy] = useState(false);
  const queryClient = useQueryClient();
  const toast = useToast();
  const run = async <T,>(action: () => Promise<T>, done: string, after?: (result: T) => void) => {
    if (busy) return;
    setBusy(true);
    try {
      const result = await action();
      after?.(result);
      void queryClient.invalidateQueries({ queryKey: mailKeys.plusFolders });
      void queryClient.invalidateQueries({ queryKey: ["mail"] });
      await queryClient.refetchQueries({ queryKey: mailKeys.folders });
      toast(done);
      onClose();
    } catch (e) {
      toast(errorText(e));
      setBusy(false);
    }
  };
  return { busy, run };
}

function NameField({ value, onChange, onEnter }: { value: string; onChange: (v: string) => void; onEnter: () => void }) {
  return (
    <input
      autoFocus
      value={value}
      maxLength={100}
      onChange={(e) => onChange(e.target.value)}
      onKeyDown={(e) => e.key === "Enter" && onEnter()}
      aria-label="Name"
      placeholder="Name des Ordners"
      className={inputClass}
    />
  );
}

export function NewFolderDialog({ accountId, onClose }: { accountId: number; onClose: () => void }) {
  const [name, setName] = useState("");
  const { busy, run } = useFolderAction(onClose);
  const clean = name.trim();
  const create = () => {
    if (clean) void run(() => createMailFolder(accountId, clean), `Ordner „${clean}“ angelegt`);
  };
  return (
    <Dialog title="Ordner anlegen" onClose={onClose}>
      <NameField value={name} onChange={setName} onEnter={create} />
      <div className="flex justify-end gap-2">
        <Btn onClick={onClose}>Abbrechen</Btn>
        <Btn variant="primary" disabled={!clean || busy} onClick={create}>
          Anlegen
        </Btn>
      </div>
    </Dialog>
  );
}

interface EditProps extends FolderTarget {
  onClose: () => void;
}

export function RenameFolderDialog({ accountId, folder, plusAddress, onClose, onRenamed }: EditProps & { onRenamed: (to: MailFolder) => void }) {
  const [name, setName] = useState(folder.name);
  const { busy, run } = useFolderAction(onClose);
  const clean = name.trim();
  const ready = clean !== "" && clean !== folder.name;
  const rename = () => {
    if (ready) void run(() => renameMailFolder(accountId, folder.path, clean), `Ordner heißt jetzt „${clean}“`, onRenamed);
  };
  return (
    <Dialog title="Ordner umbenennen" onClose={onClose}>
      <NameField value={name} onChange={setName} onEnter={rename} />
      {plusAddress && <Recreated address={plusAddress} name={folder.name} />}
      <div className="flex justify-end gap-2">
        <Btn onClick={onClose}>Abbrechen</Btn>
        <Btn variant="primary" disabled={!ready || busy} onClick={rename}>
          Umbenennen
        </Btn>
      </div>
    </Dialog>
  );
}

export function DeleteFolderDialog({ accountId, folder, plusAddress, onClose, onDeleted }: EditProps & { onDeleted: () => void }) {
  const { busy, run } = useFolderAction(onClose);
  return (
    <Dialog title={`Ordner „${folder.name}“ löschen?`} onClose={onClose}>
      <p className="text-[15px] text-[#cfcfcb]">
        {folder.total === 0
          ? "Der Ordner ist leer."
          : `${folder.total === 1 ? "Die Mail darin kommt" : `Die ${folder.total.toLocaleString("de")} Mails darin kommen`} in den Papierkorb.`}
      </p>
      {plusAddress && <Recreated address={plusAddress} name={folder.name} />}
      <div className="flex justify-end gap-2">
        <Btn onClick={onClose}>Abbrechen</Btn>
        <Btn
          disabled={busy}
          onClick={() => void run(() => deleteMailFolder(accountId, folder.path), `Ordner „${folder.name}“ gelöscht`, onDeleted)}
          className="border-nau-danger/60 text-nau-danger enabled:hover:border-nau-danger enabled:hover:bg-nau-danger/10"
        >
          {busy ? "Löscht …" : "Löschen"}
        </Btn>
      </div>
    </Dialog>
  );
}

function Recreated({ address, name }: { address: string; name: string }) {
  return (
    <p className="text-[13px] text-nau-fg-dim">
      Kommt wieder eine Mail an {address}, legt dein Mailserver „{name}“ vermutlich neu an.
    </p>
  );
}
