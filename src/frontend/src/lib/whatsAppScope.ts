import type { WhatsAppChatScope } from "@/api/source-accounts";

export const isGroup = (chatId: string) => chatId.endsWith("@g.us");

/** Kurzfassung der Freigabe, z. B. „Alle Einzelchats · 2 Gruppen · 1 Ausnahme“. */
export function describeScope(s: WhatsAppChatScope) {
  const count = (n: number, one: string, many: string) => (n > 0 ? [`${n} ${n === 1 ? one : many}`] : []);
  const people = (list: string[]) => {
    const numbers = list.filter((c) => c.endsWith("@s.whatsapp.net")).length;
    return numbers || list.filter((c) => c.endsWith("@lid")).length;
  };
  const parts = [
    ...(s.allDirectChats ? ["Alle Einzelchats"] : count(people(s.allowlist), "Einzelchat", "Einzelchats")),
    ...count(s.allowlist.filter(isGroup).length, "Gruppe", "Gruppen"),
    ...count(people(s.blocklist), "Ausnahme", "Ausnahmen"),
  ];
  return parts.join(" · ") || "Keine Chats freigegeben";
}
