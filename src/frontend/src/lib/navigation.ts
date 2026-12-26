import { createContext, useContext } from "react";
import type { AppPage } from "@/App";

export interface Navigation {
  navigate: (page: AppPage) => void;
  /** Öffnet den Kalender an diesem Tag. */
  showDay: (date: Date) => void;
}

export const NavigationContext = createContext<Navigation>({ navigate: () => {}, showDay: () => {} });

export const useNavigation = () => useContext(NavigationContext);
