// sutto (/client/sutto.js) moves between pages without loading them, so this
// script runs once: each page shown is started from here.

/** A copy in its place: the elements a page keeps would be started twice. */
function renew(el: HTMLElement) {
  const copy = el.cloneNode(true) as HTMLElement;
  const focused = document.activeElement === el;
  el.replaceWith(copy);
  if (focused) copy.focus({ preventScroll: true });
}

/** Runs start on every page shown, the first and each swapped in. */
export function onPage(start: () => void) {
  start();
  document.addEventListener("sutto:load", () => {
    for (const sel of ["nav[data-c=layout]", "main"])
      renew(document.querySelector<HTMLElement>(sel)!);
    start();
  });
}

/** False when sutto took it. */
const send = (type: string, detail?: string) =>
  document.dispatchEvent(new CustomEvent(type, { cancelable: true, detail }));

/** Drops the pages fetched ahead (after a change). */
export const forget = () => void send("sutto:clear");

/** Shows this page again with what the server has now (after an upload, a move...). */
export function refresh() {
  if (send("sutto:go")) location.reload();
}

/** Goes to url as a link would. */
export function go(url: string) {
  if (send("sutto:go", url)) location.href = url;
}
