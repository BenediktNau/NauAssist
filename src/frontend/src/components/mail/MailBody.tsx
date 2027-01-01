import { useMemo, useRef, useState } from "react";
import { ImageOff } from "lucide-react";
import { imageUrl } from "@/api/mail";
import { needsLayout } from "@/lib/mailText";

interface MailBodyProps {
  text: string;
  html: string | null;
  subject: string;
  /** Trotz HTML nur den Text zeigen. */
  plain: boolean;
}

export function MailBody({ text, html, subject, plain }: MailBodyProps) {
  if (html && !plain && needsLayout(html)) return <HtmlBody key={html.length} html={html} subject={subject} />;
  return <TextBody text={text} />;
}

const LINK = /(https?:\/\/[^\s<>"]+[^\s<>".,;:!?)\]]|[\w.+-]+@[\w-]+\.[\w.-]*\w)/g;

function TextBody({ text }: { text: string }) {
  // Zitierte Zeilen am Ende (>) zurücknehmen, damit die Antwort im Vordergrund steht.
  return (
    <div className="whitespace-pre-wrap text-[15px] leading-[1.62] text-[#e4e4e0] [overflow-wrap:anywhere]">
      {text.split("\n").map((line, i) => (
        <div key={i} className={line.startsWith(">") ? "text-nau-fg-dim" : undefined}>
          {line
            ? line.split(LINK).map((part, j) =>
                j % 2 === 1 ? (
                  <a
                    key={j}
                    href={part.startsWith("http") ? part : `mailto:${part}`}
                    target="_blank"
                    rel="noreferrer"
                    className="text-nau-blue underline underline-offset-2"
                  >
                    {part}
                  </a>
                ) : (
                  part
                ),
              )
            : "\u00a0"}
        </div>
      ))}
    </div>
  );
}

// Nicht „anywhere“: Damit schrumpfen Tabellenspalten auf einen Buchstaben, und Preise stehen senkrecht.
const BASE_CSS =
  "html{overflow-x:auto;overflow-y:hidden}body{margin:0;padding:16px;font:15px/1.55 system-ui,sans-serif;color:#1a1a1a;background:#fff;overflow-wrap:break-word}img{max-width:100%;height:auto}a{color:#1d4ed8}pre{white-space:pre-wrap}";

/** Nur überlange Zeichenketten (meist Adressen) dürfen mitten im Wort umbrechen, sonst sprengen sie ihre Spalte. */
function breakLongWords(doc: Document) {
  const walker = doc.createTreeWalker(doc.body, NodeFilter.SHOW_TEXT);
  const long: Text[] = [];
  while (walker.nextNode()) {
    const node = walker.currentNode as Text;
    if (/\S{31}/.test(node.data) && !node.parentElement?.closest("style")) long.push(node);
  }
  for (const node of long) {
    const pieces = doc.createDocumentFragment();
    node.data.split(/(\S{31,})/u).forEach((part, i) => {
      if (i % 2 === 0) return void pieces.append(part);
      for (const chunk of part.match(/\S{1,15}/gu) ?? []) pieces.append(chunk, doc.createElement("wbr"));
    });
    node.replaceWith(pieces);
  }
}

/**
 * Bereinigtes Mail-HTML in einem iframe ohne Skripte. Externe Bilder kommen erst auf Klick und
 * über unseren Server, damit Absender das Öffnen nicht mitbekommen.
 */
function HtmlBody({ html, subject }: { html: string; subject: string }) {
  const [images, setImages] = useState(false);
  const [height, setHeight] = useState(240);
  const frame = useRef<HTMLIFrameElement | null>(null);
  const blocked = html.includes("data-nau-src");

  const doc = useMemo(() => {
    const parsed = new DOMParser().parseFromString(html, "text/html");
    for (const img of parsed.querySelectorAll("img[data-nau-src]")) {
      if (images) img.setAttribute("src", imageUrl(img.getAttribute("data-nau-src")!));
      else img.remove();
    }
    breakLongWords(parsed);
    const styles = [...parsed.head.querySelectorAll("style")].map((s) => s.outerHTML).join("");
    return `<!DOCTYPE html><html><head><meta charset="utf-8"><style>${BASE_CSS}</style>${styles}</head><body>${parsed.body.innerHTML}</body></html>`;
  }, [html, images]);

  const fit = () => {
    const d = frame.current?.contentDocument;
    if (!d?.body) return;
    const measure = () => {
      if (d.documentElement.clientWidth === 0) return; // Seite gerade verborgen
      d.body.style.zoom = "1";
      // Newsletter mit fester Breite auf dem Handy verkleinern, statt seitlich zu scrollen.
      const scale = Math.max(0.5, Math.min(1, d.documentElement.clientWidth / Math.max(1, d.documentElement.scrollWidth)));
      if (scale < 0.99) d.body.style.zoom = String(scale);
      setHeight(Math.ceil(d.body.getBoundingClientRect().height) + 2);
    };
    measure();
    // Bilder laden nach und verändern die Höhe.
    for (const img of d.images) if (!img.complete) img.addEventListener("load", measure, { once: true });
  };

  return (
    <div className="grid gap-3">
      {blocked && !images && (
        <div className="flex flex-wrap items-center gap-2.5 text-[13px] text-nau-fg-dim">
          <ImageOff size={15} />
          <span>Bilder von außen sind ausgeblendet.</span>
          <button type="button" onClick={() => setImages(true)} className="cursor-pointer text-nau-fg underline underline-offset-[3px]">
            Bilder anzeigen
          </button>
        </div>
      )}
      <iframe
        ref={frame}
        title={`Inhalt der Mail ${subject}`}
        sandbox="allow-same-origin allow-popups allow-popups-to-escape-sandbox"
        srcDoc={doc}
        onLoad={fit}
        style={{ height }}
        className="w-full rounded-xl bg-white"
      />
    </div>
  );
}
