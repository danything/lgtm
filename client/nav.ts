// Moving between pages without a blank: a link's page is fetched (from hover on,
// so it is often there before the click) and only <main> and the header are
// swapped in, as SvelteKit did. Anything unusual falls back to a normal load.

type Start = () => void;
let start: Start = () => {};
/** What to run on every page shown, the first and each swapped in. */
export const onPage = (fn: Start) => {
  start = fn;
  fn();
};

const cache = new Map<string, Promise<Response>>();
const KEEP_MS = 10_000;

/** Drops the pages fetched ahead (after a change). */
export const forget = () => cache.clear();

function fetchPage(url: string): Promise<Response> {
  let p = cache.get(url);
  if (!p) {
    p = fetch(url, { headers: { accept: "text/html" } });
    cache.set(url, p);
    setTimeout(() => cache.delete(url), KEEP_MS);
    p.catch(() => cache.delete(url));
  }
  return p.then((r) => r.clone());
}

// Pages only: not the API, the pictures or a file such as /og.png.
const same = (url: URL) =>
  url.origin === location.origin &&
  !url.pathname.startsWith("/api/") &&
  !url.pathname.startsWith("/images/") &&
  !/\.\w+$/.test(url.pathname);

/** The <head> parts a page sets for itself. */
const HEAD =
  "meta[name=robots], meta[name=description], link[rel=canonical], meta[property^='og:title'], meta[property^='og:description'], meta[property^='og:url'], script[type='application/ld+json']";

// Only the last link pressed is shown, whichever answer comes back first.
let latest = 0;

/**
 * Shows the page at url, at scroll y; false when the browser has to load it
 * itself. A push keeps where this page was scrolled, for coming back.
 */
async function show(url: string, push: boolean, y = 0): Promise<boolean> {
  const mine = ++latest;
  let html: string;
  try {
    const res = await fetchPage(url);
    // Used once: the next visit asks again.
    cache.delete(url);
    // A redirect elsewhere (sign-in) or an error page: let the browser have it.
    if (
      !res.ok ||
      !res.headers.get("content-type")?.startsWith("text/html") ||
      new URL(res.url).pathname !== new URL(url).pathname
    )
      return false;
    html = await res.text();
  } catch {
    return false;
  }
  if (mine !== latest) return true;
  const next = new DOMParser().parseFromString(html, "text/html");
  const swap = () => {
    document.title = next.title;
    for (const sel of ["nav[data-c=layout]", "main"])
      document
        .querySelector(sel)
        ?.replaceWith(document.adoptNode(next.querySelector(sel)!));
    for (const old of document.head.querySelectorAll(HEAD)) old.remove();
    for (const add of next.head.querySelectorAll(HEAD))
      document.head.append(document.adoptNode(add));
    if (push) {
      history.replaceState({ y: window.scrollY }, "");
      history.pushState(null, "", url);
    }
    window.scrollTo(0, y);
    start();
  };
  if (
    document.startViewTransition &&
    !matchMedia("(prefers-reduced-motion: reduce)").matches
  ) {
    const t = document.startViewTransition(swap);
    // A quicker next move skips this one's animation; the page still swaps.
    t.ready.catch(() => {});
    t.finished.catch(() => {});
    await t.updateCallbackDone;
  } else swap();
  return true;
}

/** Shows this page again with what the server has now (after an upload, a move...). */
export async function refresh(): Promise<void> {
  cache.delete(location.href);
  if (!(await show(location.href, false, window.scrollY))) location.reload();
}

/** Goes to url as a link would. */
export async function go(to: string): Promise<void> {
  const url = new URL(to, location.href).href;
  cache.delete(url);
  if (!(await show(url, true))) location.href = url;
}

export function startNav() {
  history.scrollRestoration = "manual";
  const link = (e: Event) => {
    const a = (e.target as Element | null)?.closest?.("a");
    if (!a || a.target || a.hasAttribute("download")) return undefined;
    const url = new URL(a.href, location.href);
    return same(url) && url.href !== location.href ? url : undefined;
  };
  document.addEventListener("pointerover", (e) => {
    const url = link(e);
    if (url) void fetchPage(url.href).catch(() => {});
  });
  document.addEventListener("click", (e) => {
    if (
      e.defaultPrevented ||
      e.button !== 0 ||
      e.metaKey ||
      e.ctrlKey ||
      e.shiftKey ||
      e.altKey
    )
      return;
    const url = link(e);
    if (!url) return;
    e.preventDefault();
    void show(url.href, true).then((ok) => ok || (location.href = url.href));
  });
  // The search box is a GET form.
  document.addEventListener("submit", (e) => {
    const form = e.target as HTMLFormElement;
    if (e.defaultPrevented || form.method !== "get") return;
    const url = new URL(form.action, location.href);
    url.search = new URLSearchParams(
      new FormData(form) as unknown as Record<string, string>,
    ).toString();
    if (!same(url)) return;
    e.preventDefault();
    void show(url.href, true).then((ok) => ok || (location.href = url.href));
  });
  window.addEventListener("popstate", (e) => {
    const y = (e.state as { y?: number } | null)?.y ?? 0;
    void show(location.href, false, y).then((ok) => ok || location.reload());
  });
}
