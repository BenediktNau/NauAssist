import { createContext, useContext } from "react";

export interface Notifications {
  /** Anzahl offener Empfehlungen (Zahl am „N“). */
  count: number;
  visible: boolean;
  /** Zeigt die offenen Empfehlungen; mit `first` steht diese zuerst. */
  show: (first?: string) => void;
  /** Alle ausblenden; sie bleiben über das „N“ erreichbar. */
  hide: () => void;
}

export const NotificationContext = createContext<Notifications>({ count: 0, visible: false, show: () => {}, hide: () => {} });

export const useNotifications = () => useContext(NotificationContext);

export const suggestionKey = (id: number) => `s${id}`;
