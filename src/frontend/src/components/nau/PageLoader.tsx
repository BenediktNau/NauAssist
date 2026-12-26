import { Bone } from "./Skeleton";

/** Platzhalter für ganze Seiten ohne eigene Form (Einstellungen, Einrichtung). */
export function PageLoader({ label }: { label: string }) {
  return (
    <div role="status" aria-label={label} className="nau-skeleton mx-auto flex w-full max-w-[860px] flex-1 flex-col gap-4 px-4 py-10 lg:px-14">
      <Bone className="mb-3 h-6 w-2/5" />
      <Bone className="h-24 rounded-2xl" />
      <Bone className="h-24 rounded-2xl" />
      <Bone className="h-24 rounded-2xl" />
    </div>
  );
}
