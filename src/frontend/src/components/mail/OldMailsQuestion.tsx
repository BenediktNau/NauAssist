import { useState } from "react";
import { Trash2 } from "lucide-react";
import { Btn } from "@/components/nau/ui";
import type { OldMails } from "@/hooks/useNewsletters";

/** Nach dem Abbestellen: Sollen die alten Mails auch weg? */
export function OldMailsQuestion({ old, onTrash, onKeep }: { old: OldMails; onTrash: () => Promise<unknown>; onKeep: () => void }) {
  const [busy, setBusy] = useState(false);
  const several = old.groups.reduce((sum, g) => sum + g.addresses.length, 0) > 1;
  return (
    <div className="flex flex-wrap items-center gap-2 border-t border-nau-line py-2 text-sm">
      <span className="min-w-0 flex-1 basis-56">
        {old.count === 1 ? "Eine alte Mail" : `${old.count} alte Mails`} {several ? "dieser Absender" : "dieses Absenders"} auch in den Papierkorb legen?
      </span>
      <Btn
        icon={Trash2}
        disabled={busy}
        onClick={() => {
          setBusy(true);
          void onTrash().finally(() => setBusy(false));
        }}
      >
        {busy ? "Räumt auf …" : "In den Papierkorb"}
      </Btn>
      <Btn variant="quiet" disabled={busy} onClick={onKeep}>
        Behalten
      </Btn>
    </div>
  );
}
