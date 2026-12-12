"use client";

import { useCallback, useEffect, useRef, useState } from "react";
import { Check, Loader2, Search, Star, X } from "lucide-react";

import { browseCatalog, updateAccount, type CatalogEntry } from "@/lib/api";
import { toast } from "@/lib/toast";
import { cn } from "@/lib/utils";
import { GameCapsule } from "@/components/game-capsule";
import { Button } from "@/components/ui/button";
import { Badge } from "@/components/ui/badge";
import { Input } from "@/components/ui/input";

const SEARCH_DEBOUNCE_MS = 300;
const PAGE_SIZE = 60;
const MAX_EXTRA_GAMES = 30;

interface GameCatalogProps {
  username: string;
  /** Current primary app id, 0 = none configured yet. */
  appId: number;
  gameName: string | null;
  extraAppIds: number[];
  onClose: () => void;
  onSaved: () => void;
}

/**
 * Full-screen Steam game catalog: browse/search every Steam app and pick
 * which games the account emulates. One game is the "main" announced one
 * (stats & goal track it); the rest farm playtime alongside it.
 */
export function GameCatalog({
  username,
  appId,
  gameName,
  extraAppIds,
  onClose,
  onSaved,
}: GameCatalogProps): React.JSX.Element {
  const [query, setQuery] = useState("");
  const [items, setItems] = useState<CatalogEntry[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  const [primary, setPrimary] = useState<CatalogEntry | null>(
    appId > 0 ? { appId, name: gameName ?? String(appId) } : null,
  );
  const [extras, setExtras] = useState<CatalogEntry[]>(
    extraAppIds.map((id) => ({ appId: id, name: String(id) })),
  );

  const requestId = useRef(0);
  const searchRef = useRef<HTMLInputElement>(null);

  // A modal dialog takes the focus when it opens (WAI-ARIA dialog pattern).
  useEffect(() => {
    searchRef.current?.focus();
  }, []);

  const load = useCallback(async (search: string, pageIndex: number) => {
    const id = ++requestId.current;
    setLoading(true);
    setError(null);
    try {
      const result = await browseCatalog(search, pageIndex, PAGE_SIZE);
      if (id !== requestId.current) return;
      setTotal(result.total);
      setItems((previous) => (pageIndex === 0 ? result.items : [...previous, ...result.items]));
      setPage(pageIndex);
    } catch (err) {
      if (id !== requestId.current) return;
      setError(err instanceof Error ? err.message : "Catalog unavailable");
    } finally {
      if (id === requestId.current) setLoading(false);
    }
  }, []);

  // First page loads immediately; typing re-queries with a debounce.
  useEffect(() => {
    const timer = setTimeout(() => void load(query.trim(), 0), query ? SEARCH_DEBOUNCE_MS : 0);
    return (): void => {
      clearTimeout(timer);
    };
  }, [query, load]);

  // The page behind the overlay should not scroll.
  useEffect(() => {
    const previous = document.body.style.overflow;
    document.body.style.overflow = "hidden";
    return (): void => {
      document.body.style.overflow = previous;
    };
  }, []);

  useEffect(() => {
    function handleKey(event: KeyboardEvent): void {
      if (event.key === "Escape") onClose();
    }
    document.addEventListener("keydown", handleKey);
    return (): void => {
      document.removeEventListener("keydown", handleKey);
    };
  }, [onClose]);

  function selectionOf(entry: CatalogEntry): "main" | "extra" | null {
    if (primary?.appId === entry.appId) return "main";
    if (extras.some((extra) => extra.appId === entry.appId)) return "extra";
    return null;
  }

  function toggle(entry: CatalogEntry): void {
    setError(null);
    const current = selectionOf(entry);

    if (current === "main") {
      // Removing the main game promotes the first extra, if any.
      setPrimary(extras[0] ?? null);
      setExtras((previous) => previous.slice(primary && extras[0] ? 1 : 0));
      return;
    }
    if (current === "extra") {
      setExtras((previous) => previous.filter((extra) => extra.appId !== entry.appId));
      return;
    }
    if (!primary) {
      setPrimary(entry);
      return;
    }
    if (extras.length >= MAX_EXTRA_GAMES) {
      setError(`Max ${MAX_EXTRA_GAMES} extra games.`);
      return;
    }
    setExtras((previous) => [...previous, entry]);
  }

  function makeMain(entry: CatalogEntry): void {
    setExtras((previous) => {
      const rest = previous.filter((extra) => extra.appId !== entry.appId);
      return primary ? [primary, ...rest] : rest;
    });
    setPrimary(entry);
  }

  async function handleSave(): Promise<void> {
    setSaving(true);
    setError(null);
    try {
      // appId 0 = no game: the backend clears it and the running session stops.
      // A swap keeps the session logged on, so no game change costs a relogon.
      await updateAccount(username, {
        appId: primary?.appId ?? 0,
        gameName: primary && !/^\d+$/.test(primary.name) ? primary.name : undefined,
        extraAppIds: extras.map((extra) => extra.appId),
      });
      toast(primary ? `Saved the games of ${username}.` : `Removed the game of ${username}.`);
      onSaved();
    } catch (err) {
      setError(err instanceof Error ? err.message : "Request failed");
      setSaving(false);
    }
  }

  const selectedCount = (primary ? 1 : 0) + extras.length;
  const hasMore = items.length < total;

  return (
    <div
      className="fixed inset-0 z-50 flex items-center justify-center bg-background/85 p-0 backdrop-blur-sm sm:p-6 md:p-8"
      role="dialog"
      aria-modal="true"
      aria-label={`Game catalog for ${username}`}
    >
      {/* Pointer-only backdrop: Escape and the Close button cover the keyboard. */}
      <div aria-hidden className="absolute inset-0" onMouseDown={onClose} />
      <div className="relative flex h-dvh w-full max-w-5xl flex-col overflow-hidden border border-border bg-card shadow-2xl sm:h-full sm:rounded-lg">
        {/* Header */}
        <div className="flex flex-wrap items-center gap-3 border-b border-divider px-4 py-3 sm:px-5 sm:py-4">
          <div className="min-w-0 flex-1">
            <h2 className="text-base font-semibold">Game catalog</h2>
            <p className="truncate font-mono text-xs text-muted-foreground">{username}</p>
          </div>
          <div className="relative order-3 w-full sm:order-none sm:w-72">
            <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-muted-foreground" />
            <Input
              ref={searchRef}
              value={query}
              onChange={(event) => {
                setQuery(event.target.value);
              }}
              placeholder="Search all Steam games…"
              className="pl-9"
            />
          </div>
          <Button size="icon" variant="ghost" aria-label="Close" onClick={onClose}>
            <X />
          </Button>
        </div>

        {/* Grid */}
        <div className="flex-1 overflow-y-auto p-4 sm:p-5">
          {items.length === 0 && !loading ? (
            <p className="py-16 text-center text-sm text-muted-foreground">
              {error ?? "No games match this search."}
            </p>
          ) : (
            <>
              <p className="mb-3 text-[13px] text-muted-foreground">
                {total.toLocaleString()} {total === 1 ? "game" : "games"}
              </p>
              <ul className="grid grid-cols-2 gap-3 xs:grid-cols-3 sm:grid-cols-4 md:grid-cols-5 lg:grid-cols-6">
                {items.map((entry) => {
                  const selection = selectionOf(entry);
                  return (
                    <li key={entry.appId} className="relative">
                      {/* Steam-library-style portrait cover; name appears on hover */}
                      <button
                        type="button"
                        onClick={() => {
                          toggle(entry);
                        }}
                        title={entry.name}
                        className={cn(
                          "group relative block aspect-[2/3] w-full overflow-hidden rounded-lg border text-left transition-[border-color,transform] hover:border-meter motion-safe:hover:-translate-y-0.5",
                          selection ? "border-foreground ring-2 ring-foreground" : "border-border",
                        )}
                      >
                        <GameCapsule
                          appId={entry.appId}
                          variant="portrait"
                          fallbackLabel={entry.name}
                          className="absolute inset-0 h-full w-full rounded-none border-0"
                        />
                        <span
                          className={cn(
                            "absolute inset-x-0 bottom-0 bg-gradient-to-t from-black/85 via-black/50 to-transparent px-2 pb-1.5 pt-6 text-[11px] font-medium leading-tight text-white transition-opacity",
                            selection ? "opacity-100" : "opacity-0 group-hover:opacity-100",
                          )}
                        >
                          <span className="line-clamp-2">{entry.name}</span>
                        </span>
                        {selection === "main" && (
                          <Badge
                            variant="success"
                            className="absolute left-1.5 top-1.5 bg-background/85 shadow backdrop-blur"
                          >
                            <Star className="mr-1 size-3" /> Main
                          </Badge>
                        )}
                        {selection === "extra" && (
                          <Badge
                            variant="default"
                            className="absolute left-1.5 top-1.5 bg-background/85 shadow backdrop-blur"
                          >
                            <Check className="mr-1 size-3" /> Extra
                          </Badge>
                        )}
                      </button>
                      {selection === "extra" && (
                        <button
                          type="button"
                          title="Make this the main game"
                          aria-label={`Make ${entry.name} the main game`}
                          onClick={() => {
                            makeMain(entry);
                          }}
                          className="absolute right-1.5 top-1.5 rounded-md bg-background/80 p-1.5 text-muted-foreground backdrop-blur transition-colors hover:text-foreground"
                        >
                          <Star className="size-3.5" />
                        </button>
                      )}
                    </li>
                  );
                })}
              </ul>
              <div className="flex justify-center py-5">
                {loading ? (
                  <Loader2 className="size-5 animate-spin text-muted-foreground" />
                ) : (
                  hasMore && (
                    <Button variant="outline" onClick={() => void load(query.trim(), page + 1)}>
                      Load more ({(total - items.length).toLocaleString()} left)
                    </Button>
                  )
                )}
              </div>
            </>
          )}
        </div>

        {/* Footer: current pick + save */}
        <div className="border-t border-divider px-4 py-3 sm:px-5 sm:py-4">
          <div className="flex flex-wrap items-center gap-3">
            <div className="flex min-w-0 flex-1 flex-wrap items-center gap-1.5">
              {selectedCount === 0 ? (
                <p className="text-sm text-muted-foreground">
                  {appId > 0
                    ? "No game selected — saving removes the current one and stops the presence."
                    : "Pick the games this account plays — first one becomes the main game."}
                </p>
              ) : (
                <>
                  {primary && (
                    <Badge variant="success">
                      <Star className="mr-1 size-3" />
                      {primary.name}
                    </Badge>
                  )}
                  {extras.map((extra) => (
                    <Badge key={extra.appId} variant="default">
                      {extra.name}
                    </Badge>
                  ))}
                  <span className="text-[13px] text-muted-foreground">
                    {extras.length}/{MAX_EXTRA_GAMES} extras
                  </span>
                </>
              )}
            </div>
            <div className="flex w-full shrink-0 gap-2 sm:w-auto">
              <Button variant="outline" className="flex-1 sm:flex-none" onClick={onClose}>
                Cancel
              </Button>
              <Button
                className="flex-1 sm:flex-none"
                variant={primary ? "primary" : "destructive"}
                onClick={() => void handleSave()}
                pending={saving}
                disabled={!primary && appId === 0}
              >
                {primary ? "Save games" : "Remove game"}
              </Button>
            </div>
          </div>
          {error && items.length > 0 && (
            <p role="alert" className="mt-2 text-[13px] text-destructive">
              {error}
            </p>
          )}
        </div>
      </div>
    </div>
  );
}
