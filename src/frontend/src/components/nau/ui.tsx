import { useEffect, useLayoutEffect, useRef, useState, type AnchorHTMLAttributes, type ButtonHTMLAttributes, type ComponentType, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { X } from "lucide-react";
import { cn } from "@/lib/utils";

export type IconType = ComponentType<{ size?: number; strokeWidth?: number; className?: string }>;

interface IconButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  icon: IconType;
  label: string;
  size?: number;
  active?: boolean;
}

/** Runder Knopf nur mit Symbol; `label` ist Tooltip und Vorlesetext. */
export function IconButton({ icon: Icon, label, size = 18, active, className, ...rest }: IconButtonProps) {
  return (
    <button
      type="button"
      aria-label={label}
      title={label}
      className={cn(
        "inline-grid h-11 w-11 shrink-0 cursor-pointer place-items-center rounded-[10px] transition-colors hover:bg-white/[0.06] hover:text-nau-fg disabled:cursor-default disabled:opacity-40 lg:h-[38px] lg:w-[38px]",
        active ? "text-nau-accent hover:text-nau-accent" : "text-nau-fg-dim",
        className,
      )}
      {...rest}
    >
      <Icon size={size} strokeWidth={1.8} />
    </button>
  );
}

interface BtnProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  icon?: IconType;
  variant?: "primary" | "line" | "quiet";
}

const btnClass = (variant: BtnProps["variant"], className?: string) =>
  cn(
    "inline-flex min-h-11 shrink-0 cursor-pointer items-center justify-center gap-2 whitespace-nowrap rounded-[11px] border px-4 font-sans text-sm font-semibold transition-colors disabled:cursor-default disabled:opacity-40 lg:min-h-[38px]",
    variant === "primary" && "border-nau-accent bg-nau-accent text-nau-bg not-disabled:hover:bg-yellow-300",
    variant === "line" && "border-nau-line text-nau-fg not-disabled:hover:border-nau-line-strong not-disabled:hover:bg-white/[0.04]",
    variant === "quiet" && "border-transparent px-2.5 font-medium text-nau-fg-dim not-disabled:hover:text-nau-fg",
    className,
  );

export function Btn({ icon: Icon, variant = "line", className, children, ...rest }: BtnProps) {
  return (
    <button type="button" className={btnClass(variant, className)} {...rest}>
      {Icon && <Icon size={16} strokeWidth={2} />}
      {children}
    </button>
  );
}

interface LinkBtnProps extends AnchorHTMLAttributes<HTMLAnchorElement> {
  icon?: IconType;
  variant?: BtnProps["variant"];
}

/** Sieht aus wie ein Knopf, öffnet aber eine fremde Seite in einem neuen Tab. */
export function LinkBtn({ icon: Icon, variant = "line", className, children, ...rest }: LinkBtnProps) {
  return (
    <a target="_blank" rel="noopener noreferrer" className={btnClass(variant, className)} {...rest}>
      {Icon && <Icon size={16} strokeWidth={2} />}
      {children}
    </a>
  );
}

interface ChipProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  active?: boolean;
}

export function Chip({ active, className, ...rest }: ChipProps) {
  return (
    <button
      type="button"
      aria-pressed={active}
      className={cn(
        "inline-flex min-h-[38px] shrink-0 cursor-pointer items-center gap-1.5 whitespace-nowrap rounded-full border px-3.5 font-sans text-[13px] transition-colors disabled:cursor-default disabled:opacity-40 lg:min-h-8 lg:px-3",
        active
          ? "border-nau-accent/50 bg-nau-accent/[0.13] text-nau-accent"
          : "border-nau-line text-[#cfcfcb] enabled:hover:border-nau-line-strong enabled:hover:text-nau-fg",
        className,
      )}
      {...rest}
    />
  );
}

/** Waagerecht wischbare Chip-Zeile. */
export function ChipRow({ className, children }: { className?: string; children: ReactNode }) {
  return <div className={cn("nau-no-scrollbar flex gap-1.5 overflow-x-auto", className)}>{children}</div>;
}

export const inputClass =
  "h-[42px] w-full rounded-[10px] border border-nau-line bg-[#0d0d0e] px-3 font-sans text-base text-nau-fg placeholder:text-nau-fg-dim focus:border-nau-accent focus:outline-none lg:text-sm";

/** Kleines gelbes „N“ vor allem, was von Nau kommt. */
export function NauBadge({ className }: { className?: string }) {
  return (
    <span
      aria-hidden="true"
      className={cn(
        "grid h-6 w-6 shrink-0 place-items-center rounded-[7px] bg-nau-accent font-mono text-[11px] font-bold text-nau-bg",
        className,
      )}
    >
      N
    </span>
  );
}

export interface MenuItem {
  icon?: IconType;
  dot?: string;
  label: string;
  hint?: string;
  active?: boolean;
  onSelect: () => void;
}

interface MenuProps {
  /** Knopf, an dem das Menü auf dem Desktop hängt; auf dem Handy kommt es von unten. */
  anchor: DOMRect;
  items: MenuItem[];
  onClose: () => void;
}

export function Menu({ anchor, items, onClose }: MenuProps) {
  const ref = useRef<HTMLDivElement | null>(null);
  const [pos, setPos] = useState<{ left: number; top: number } | null>(null);

  useLayoutEffect(() => {
    const el = ref.current;
    if (!el) return;
    const below = anchor.bottom + 6;
    const top = below + el.offsetHeight > window.innerHeight - 8 ? Math.max(8, anchor.top - el.offsetHeight - 6) : below;
    setPos({ left: Math.max(8, Math.min(anchor.left, window.innerWidth - el.offsetWidth - 8)), top });
    el.querySelector("button")?.focus({ preventScroll: true });
  }, [anchor]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "Escape") return;
      e.stopPropagation();
      onClose();
    };
    document.addEventListener("keydown", onKey, true);
    return () => document.removeEventListener("keydown", onKey, true);
  }, [onClose]);

  return createPortal(
    <div className="fixed inset-0 z-[70] bg-black/50 lg:bg-transparent" onClick={onClose} role="dialog" aria-label="Menü">
      <div
        ref={ref}
        role="menu"
        onClick={(e) => e.stopPropagation()}
        style={pos ? { "--l": `${pos.left}px`, "--t": `${pos.top}px` } as React.CSSProperties : undefined}
        className="absolute inset-x-0 bottom-0 max-h-[80%] overflow-y-auto rounded-t-3xl border border-nau-line-strong bg-[#1a1a1c] px-2.5 pb-[calc(1.25rem+env(safe-area-inset-bottom))] pt-3.5 shadow-[0_18px_50px_#000] lg:inset-x-auto lg:bottom-auto lg:left-[var(--l)] lg:top-[var(--t)] lg:max-h-[420px] lg:min-w-60 lg:rounded-2xl lg:p-1.5"
      >
        {items.map((it) => (
          <button
            key={it.label + (it.hint ?? "")}
            type="button"
            role="menuitem"
            onClick={() => {
              onClose();
              it.onSelect();
            }}
            className={cn(
              "flex min-h-[50px] w-full cursor-pointer items-center gap-3 rounded-[9px] px-3 py-1.5 text-left font-sans text-base hover:bg-white/[0.08] lg:min-h-[38px] lg:text-sm",
              it.active && "text-nau-accent",
            )}
          >
            {it.dot && <span className="h-2.5 w-2.5 shrink-0 rounded-full" style={{ background: it.dot }} />}
            {it.icon && <it.icon size={17} strokeWidth={1.8} className="shrink-0" />}
            <span className="min-w-0">
              <span className="block truncate">{it.label}</span>
              {it.hint && <span className="block truncate text-[13px] text-nau-fg-dim">{it.hint}</span>}
            </span>
          </button>
        ))}
      </div>
    </div>,
    document.body,
  );
}

interface DialogProps {
  title: string;
  onClose: () => void;
  children: ReactNode;
}

/** Dialog in der Mitte, auf dem Handy von unten. */
export function Dialog({ title, onClose, children }: DialogProps) {
  const ref = useRef<HTMLDivElement | null>(null);
  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    if (!ref.current?.contains(document.activeElement)) ref.current?.focus({ preventScroll: true });
    return () => before?.focus?.({ preventScroll: true });
  }, []);

  return createPortal(
    <div
      className="fixed inset-0 z-[65] grid items-end justify-items-center bg-black/60 lg:place-items-center lg:p-4"
      onMouseDown={(e) => e.target === e.currentTarget && onClose()}
    >
      <div
        ref={ref}
        role="dialog"
        aria-modal="true"
        aria-label={title}
        tabIndex={-1}
        onKeyDown={(e) => {
          if (e.key !== "Escape") return;
          e.stopPropagation();
          onClose();
        }}
        className="grid max-h-[92dvh] w-full gap-4 overflow-y-auto rounded-t-3xl border border-nau-line-strong bg-[#141415] p-5 pb-[calc(1.5rem+env(safe-area-inset-bottom))] font-sans text-nau-fg outline-none motion-safe:animate-nau-mech-fade lg:max-w-[560px] lg:rounded-[20px] lg:pb-5"
      >
        <div className="flex items-center gap-2">
          <h2 className="min-w-0 flex-1 text-lg font-semibold">{title}</h2>
          <IconButton icon={X} label="Schließen" onClick={onClose} />
        </div>
        {children}
      </div>
    </div>,
    document.body,
  );
}
