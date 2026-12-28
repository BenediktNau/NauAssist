import type { MailFolder } from "@/api/mail";

export interface FolderNode {
  folder: MailFolder;
  depth: number;
}

const byName = (a: MailFolder, b: MailFolder) => a.name.localeCompare(b.name, "de", { sensitivity: "base", numeric: true });

/** Ist `child` direkt in `parent` abgelegt? Das Trennzeichen (/ oder .) bestimmt der Mailserver. */
const isChild = (parent: MailFolder, child: MailFolder) =>
  parent !== child &&
  child.path.startsWith(parent.path) &&
  child.path.endsWith(child.name) &&
  child.path.length === parent.path.length + 1 + child.name.length;

/** Alphabetisch, Unterordner jeweils unter ihrem Ordner. */
export function folderTree(folders: MailFolder[]): FolderNode[] {
  const sorted = [...folders].sort(byName);
  const walk = (folder: MailFolder, depth: number): FolderNode[] => [
    { folder, depth },
    ...sorted.filter((f) => isChild(folder, f)).flatMap((f) => walk(f, depth + 1)),
  ];
  return sorted.filter((f) => !sorted.some((p) => isChild(p, f))).flatMap((f) => walk(f, 0));
}

/** Name für alle Plus-Adressen zusammen: „mail+…“, wenn sie denselben Anfang haben. */
export function plusLabel(addresses: string[]): string {
  const starts = new Set(addresses.map((a) => a.slice(0, a.indexOf("+") + 1)));
  return starts.size === 1 ? `${[...starts][0]}…` : "Plus-Adressen";
}
