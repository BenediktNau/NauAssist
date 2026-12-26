const KEY = "nau.whatsapp.pairing";

/**
 * Angefangene WhatsApp-Kopplung (Session-ID). Am Handy wechselt man dafür zu WhatsApp; lädt das
 * Gerät NauAssist währenddessen neu, geht es damit an derselben Stelle weiter.
 */
export const pendingPairing = {
  get: () => window.localStorage.getItem(KEY),
  set: (id: string) => window.localStorage.setItem(KEY, id),
  clear: () => window.localStorage.removeItem(KEY),
};
