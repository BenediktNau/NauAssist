import { createContext, useContext } from "react";
import type { useChat } from "@/hooks/useChat";

/** Ein Chat für die ganze App: Chat-Seite und Schnellchat teilen Verlauf und laufende Antwort. */
export const ChatContext = createContext<ReturnType<typeof useChat> | null>(null);

export function useChatContext() {
  const chat = useContext(ChatContext);
  if (!chat) throw new Error("ChatContext fehlt");
  return chat;
}
