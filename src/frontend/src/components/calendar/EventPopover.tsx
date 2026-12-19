import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { addDays, differenceInCalendarDays, format } from "date-fns";
import { de } from "date-fns/locale";
import type { ParsedEvent } from "./utils";
import { categoryColor, useCategoryContext } from "./eventColors";
import { EventLabel } from "./EventLabel";
import {
  positionPopover,
  POPOVER_GAP,
  POPOVER_MARGIN,
  type PopoverPosition,
} from "./positionPopover";

export interface PopoverState {
  event: ParsedEvent;
  anchor: DOMRect;
  pinned: boolean;
}

interface EventPopoverProps {
  state: PopoverState;
  onClose: () => void;
  onMouseEnter: () => void;
  onMouseLeave: () => void;
  /** Gesetzt = Termin ist bearbeitbar (Buttons im angehefteten Popover). */
  onEdit?: (event: ParsedEvent) => void;
  onDelete?: (event: ParsedEvent) => void;
}

const MAX_WIDTH = 320;

export function EventPopover({ state, onClose, onMouseEnter, onMouseLeave, onEdit, onDelete }: EventPopoverProps) {
  const catCtx = useCategoryContext();
  const ref = useRef<HTMLDivElement | null>(null);
  const [position, setPosition] = useState<PopoverPosition | null>(null);
  // Viewport-Maße als State halten, damit Resize/Orientation-Change ein
  // Reposition auslöst und das Popover nicht mit veralteten Maßen herausragt.
  const [viewport, setViewport] = useState(() => ({
    width: window.innerWidth,
    height: window.innerHeight,
  }));

  useEffect(() => {
    const onResize = () =>
      setViewport({ width: window.innerWidth, height: window.innerHeight });
    window.addEventListener("resize", onResize);
    return () => window.removeEventListener("resize", onResize);
  }, []);

  // Breite nie breiter als der Viewport (schmales Handy): so passt das Popover
  // immer mit Rand neben den Termin und kann sauber geklemmt werden.
  const maxWidth = Math.max(0, Math.min(MAX_WIDTH, viewport.width - 2 * POPOVER_MARGIN));

  useLayoutEffect(() => {
    const el = ref.current;
    if (!el) return;
    const rect = el.getBoundingClientRect();
    setPosition(
      positionPopover(
        state.anchor,
        { width: rect.width, height: rect.height },
        viewport,
      ),
    );
  }, [state.anchor, viewport]);

  useEffect(() => {
    if (!state.pinned) return;
    const onDocClick = (e: MouseEvent) => {
      if (ref.current && !ref.current.contains(e.target as Node)) {
        onClose();
      }
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") onClose();
    };
    document.addEventListener("mousedown", onDocClick);
    document.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", onDocClick);
      document.removeEventListener("keydown", onKey);
    };
  }, [state.pinned, onClose]);

  const { event } = state;
  const dateLine = formatRange(event);

  const content = (
    <div
      ref={ref}
      onMouseEnter={onMouseEnter}
      onMouseLeave={onMouseLeave}
      className="pointer-events-auto fixed z-[80] nau-glass overflow-hidden rounded-2xl p-4 shadow-[0_16px_48px_rgba(0,0,0,0.55)] animate-nau-mech-open will-change-transform"
      style={{
        top: position?.top ?? state.anchor.top,
        left: position?.left ?? state.anchor.right + POPOVER_GAP,
        maxWidth,
        visibility: position ? "visible" : "hidden",
        transformOrigin: position?.origin ?? "top left",
      }}
    >
      <div className="animate-nau-mech-fade">
        <div className="font-sans text-sm font-medium leading-snug text-nau-fg">
          <EventLabel event={event} />
        </div>
        {(event.category || event.isImportant) && (
          <div className="mt-1.5 flex flex-wrap gap-1.5 font-sans text-[11px]">
            {event.category && (
              <span
                className="rounded-full px-2 py-0.5"
                style={{ background: `${categoryColor(event.category, catCtx)}26`, color: categoryColor(event.category, catCtx) }}
              >
                {event.category}
              </span>
            )}
            {event.isImportant && (
              <span className="rounded-full bg-white/[0.1] px-2 py-0.5 text-nau-fg">Wichtig</span>
            )}
          </div>
        )}
        <div className="mt-1 font-mono text-[10px] tracking-mono text-nau-fg-dim">
          {dateLine}
        </div>
        {event.isSeriesInstance && (
          <div className="mt-1 font-mono text-[9px] tracking-mono text-nau-fg-dim">
            ↻ TEIL EINER SERIE
          </div>
        )}
        {event.location && (
          <div className="mt-2 font-sans text-[12px] text-nau-fg-dim">
            @ {event.location}
          </div>
        )}
        {event.description && (
          <div className="mt-2 max-h-[180px] overflow-y-auto font-sans text-[12px] leading-relaxed text-nau-fg whitespace-pre-wrap">
            {event.description}
          </div>
        )}
        {state.pinned && (
          <div className="mt-3 flex flex-wrap gap-2">
            {onEdit && (
              <button
                type="button"
                onClick={() => onEdit(event)}
                className="cursor-pointer rounded-lg border-none bg-white/[0.1] px-3 py-1.5 font-sans text-xs text-nau-fg hover:bg-white/[0.16]"
              >
                Bearbeiten
              </button>
            )}
            {onDelete && (
              <button
                type="button"
                onClick={() => onDelete(event)}
                className="cursor-pointer rounded-lg border-none bg-transparent px-3 py-1.5 font-sans text-xs text-nau-danger hover:bg-white/[0.05]"
              >
                Löschen
              </button>
            )}
            <button
              type="button"
              onClick={onClose}
              className="ml-auto cursor-pointer rounded-lg border border-nau-line bg-transparent px-3 py-1.5 font-sans text-xs text-nau-fg-dim"
            >
              Schließen
            </button>
          </div>
        )}
      </div>
    </div>
  );

  return createPortal(content, document.body);
}

function formatRange(event: ParsedEvent): string {
  if (event.isAllDay) {
    const inclusiveEnd = addDays(event.endDate, -1);
    const days = differenceInCalendarDays(inclusiveEnd, event.startDate) + 1;
    if (days <= 1) {
      return `${format(event.startDate, "EEE d. MMM yyyy", { locale: de }).toUpperCase()} · GANZTAG`;
    }
    return `${format(event.startDate, "d. MMM", { locale: de })} – ${format(inclusiveEnd, "d. MMM yyyy", { locale: de })} · ${days} TAGE`;
  }
  const sameDay =
    event.startDate.toDateString() === event.endDate.toDateString();
  if (sameDay) {
    return `${format(event.startDate, "EEE d. MMM", { locale: de }).toUpperCase()} · ${format(event.startDate, "HH:mm")}–${format(event.endDate, "HH:mm")}`;
  }
  return `${format(event.startDate, "d.M. HH:mm")} – ${format(event.endDate, "d.M. HH:mm")}`;
}
