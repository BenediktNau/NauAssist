import { createContext, useContext } from "react";

export interface AuthState {
  enabled: boolean;
  username: string | null;
  email: string | null;
  /**
   * Darf instanzweite Einstellungen ändern (LLM-Host/-Modell, System-Prompt,
   * Google-OAuth-Client). Ohne Auth (Single-User) immer true; mit Auth nur mit der
   * Keycloak-Rolle `nauassist-admin`. Das Backend erzwingt das — hier nur für die UI.
   */
  isAdmin: boolean;
  logout: () => Promise<void>;
}

export const AuthContext = createContext<AuthState>({
  enabled: false,
  username: null,
  email: null,
  isAdmin: true,
  logout: async () => {},
});

export function useAuth(): AuthState {
  return useContext(AuthContext);
}
