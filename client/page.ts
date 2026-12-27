// htmx (/client/htmx.js) moves between pages without loading them, so this
// script runs once: each page shown is started from here.
declare global {
  interface Window {
    /** Missing where the Dockerfile did not put it; links then load pages. */
    htmx?: {
      process(el: Element): void;
      ajax(method: string, url: string, options: object): Promise<void>;
    };
  }
}

/** A copy in its place: the elements a page keeps would be started twice. */
function renew(el: HTMLElement) {
  const copy = el.cloneNode(true) as HTMLElement;
  const focused = document.activeElement === el;
  el.replaceWith(copy);
  window.htmx?.process(copy);
  if (focused) copy.focus({ preventScroll: true });
}

/** Runs start on every page shown, the first and each swapped in. */
export function onPage(start: () => void) {
  start();
  document.addEventListener("htmx:after:settle", () => {
    for (const sel of ["nav[data-c=layout]", "main"])
      renew(document.querySelector<HTMLElement>(sel)!);
    start();
  });
}

/** Drops the pages fetched ahead (after a change); the links' own state holds them. */
export function forget() {
  for (const a of document.querySelectorAll<
    HTMLAnchorElement & { _htmx?: { preload?: unknown } }
  >("a"))
    delete a._htmx?.preload;
}

/** Shows this page again with what the server has now (after an upload, a move...). */
export function refresh() {
  if (!window.htmx) return location.reload();
  void window.htmx.ajax("GET", location.pathname + location.search, {
    target: "body",
    swap: "innerMorph",
  });
}

/** Goes to url as a link would. */
export function go(url: string) {
  if (!window.htmx) return location.assign(url);
  void window.htmx.ajax("GET", url, {
    target: "body",
    swap: "innerMorph show:top",
    push: "true",
  });
}
