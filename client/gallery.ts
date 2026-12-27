// The tiles (Gallery.svelte): a click copies the picture's tag, the buttons on
// it preview, delete or move it, and more tiles load as the end comes near. On
// /mine, tiles can be ticked and moved together (folders.ts drives the bar).
import { FIRST_LIMIT, PER_PAGE, STRIP_LIMIT, STRIP_MAX } from "./paging.ts";
import { MOVE_MAX } from "./folders.ts";
import { api, armOnce, ApiError, postJson } from "./api.ts";
import { copyAndReport, copyText, lgtmImgTag } from "./clipboard.ts";
import { setError, setMessage } from "./toast.ts";

export type File = {
  name: string;
  isDeletable: boolean;
  width: number;
  height: number;
  folderId: number | null;
};

/** Ticked tiles on /mine, moved together from the bar. */
export const selected = new Set<string>();
let listener = () => {};
/** Called now and whenever the ticks change. */
export const onSelect = (fn: () => void) => {
  listener = fn;
  fn();
};
const changed = () => {
  for (const g of galleries) g.showTicks();
  listener();
};

const galleries: Gallery[] = [];

/** Tiles of an image the server does not keep any more. */
const fileOf = (tile: HTMLElement): File => ({
  name: tile.dataset.name ?? "",
  isDeletable: tile.dataset.deletable !== undefined,
  width: Number(tile.dataset.width),
  height: Number(tile.dataset.height),
  folderId: tile.dataset.folder ? Number(tile.dataset.folder) : null,
});

// An image can finish before the script runs, and a broken one never will.
function markLoaded(img: HTMLImageElement) {
  const done = () => img.classList.add("loaded");
  if (img.complete) return done();
  img.addEventListener("load", done, { once: true });
  img.addEventListener("error", done, { once: true });
}

class Gallery {
  readonly tiles: HTMLElement;
  readonly strip: boolean;
  readonly template: HTMLTemplateElement;
  readonly dialog: HTMLDialogElement | null;
  isGetting = false;
  isDone: boolean;
  copiedTimer: ReturnType<typeof setTimeout> | undefined;
  previewing: HTMLElement | undefined;

  constructor(tiles: HTMLElement) {
    this.tiles = tiles;
    this.strip = tiles.classList.contains("strip");
    this.template = tiles.querySelector("template[data-tile]")!;
    // The dialog and the page's sentinel are the gallery's next siblings.
    const after = (sel: string) => {
      for (let e = tiles.nextElementSibling; e; e = e.nextElementSibling)
        if (e.matches(sel)) return e;
      return null;
    };
    this.dialog = after("dialog[data-preview]") as HTMLDialogElement | null;
    this.isDone =
      Number(tiles.dataset.count) < (this.strip ? STRIP_LIMIT : FIRST_LIMIT) ||
      (this.strip && this.items().length >= STRIP_MAX);
    for (const tile of this.items()) {
      this.wire(tile);
      this.badge(tile, false);
    }
    this.showTicks();
    this.wireDialog();
    const sentinel = this.strip
      ? tiles.querySelector<HTMLElement>("[data-sentinel]")
      : (after("[data-sentinel]") as HTMLElement | null);
    if (!sentinel) return;
    // Starts 800px early; at 300px a quick scroll outran the fetch. A row
    // watches its own sideways scroll, which the window's margin cannot reach.
    const observer = new IntersectionObserver(
      (entries) => {
        if (entries.some((e) => e.isIntersecting))
          void this.loadMore(observer, sentinel);
      },
      this.strip
        ? { root: tiles, rootMargin: "0px 800px 0px 0px" }
        : { rootMargin: "0px 0px 800px 0px" },
    );
    observer.observe(sentinel);
  }

  items(): HTMLElement[] {
    return [...this.tiles.querySelectorAll<HTMLElement>(":scope > .tile")];
  }

  wire(tile: HTMLElement) {
    const file = () => fileOf(tile);
    markLoaded(tile.querySelector("img")!);
    tile.querySelector(".pic")!.addEventListener("click", () => {
      // While anything is ticked, a click on a picture ticks it instead of copying.
      if (selected.size > 0 && tile.querySelector(".check"))
        toggle(file().name);
      else void this.copyTile(tile);
    });
    tile.querySelector(".check")?.addEventListener("click", (e) => {
      e.stopPropagation();
      toggle(file().name);
    });
    tile.querySelector(".move")?.addEventListener("click", (e) => {
      e.stopPropagation();
      openMove([file()]);
    });
    const del = tile.querySelector<HTMLButtonElement>(".delete");
    if (del)
      wireDelete(
        del,
        () => file().name,
        () => this.remove(file().name),
      );
    tile.querySelector(".preview")!.addEventListener("click", (e) => {
      // The tile underneath copies, so this must not.
      e.stopPropagation();
      this.preview(tile);
    });
  }

  /** A tile for a fetched file, from the blank one the server rendered. */
  make(file: File, index: number): HTMLElement {
    const tile = this.template.content.firstElementChild!.cloneNode(
      true,
    ) as HTMLElement;
    tile.dataset.name = file.name;
    tile.dataset.width = String(file.width);
    tile.dataset.height = String(file.height);
    if (file.folderId !== null) tile.dataset.folder = String(file.folderId);
    tile.style.setProperty("--i", String(index % 12));
    if (this.strip) tile.style.aspectRatio = `${file.width} / ${file.height}`;
    const img = tile.querySelector("img")!;
    img.src = `/images/${encodeURIComponent(file.name)}`;
    img.width = file.width;
    img.height = file.height;
    img.loading = "lazy";
    // The template has every button; a file that is not one's own loses them.
    if (!file.isDeletable) {
      delete tile.dataset.deletable;
      tile.querySelector(".check")?.remove();
      tile.querySelector(".move")?.remove();
      tile.querySelector(".delete")?.remove();
    }
    return tile;
  }

  // Success shows on the tile; failure has nowhere there, so it toasts.
  async copyTile(tile: HTMLElement) {
    if (!(await copyText(lgtmImgTag(fileOf(tile).name)))) {
      setError("コピーできませんでした");
      return;
    }
    for (const t of this.items()) if (t !== tile) this.badge(t, false);
    this.badge(tile, true);
    clearTimeout(this.copiedTimer);
    this.copiedTimer = setTimeout(() => this.badge(tile, false), 1200);
  }

  /** Swaps the badge's words, remade so its entrance plays again. */
  badge(tile: HTMLElement, done: boolean) {
    const badge = tile.querySelector(".badge")!;
    if (badge.classList.contains("done") === done) return;
    badge.classList.toggle("done", done);
    const say = badge.querySelector(".say")!;
    const fresh = say.cloneNode(true) as HTMLElement;
    const blank = this.template.content.querySelector(".say")!;
    fresh.replaceChildren(
      ...(done ? tickContent() : [...blank.cloneNode(true).childNodes]),
    );
    say.replaceWith(fresh);
  }

  preview(tile: HTMLElement) {
    const dialog = this.dialog;
    if (!dialog) return;
    const file = fileOf(tile);
    this.previewing = tile;
    const img = dialog.querySelector("img")!;
    img.src = `/images/${encodeURIComponent(file.name)}`;
    img.width = file.width;
    img.height = file.height;
    // Width from the proportions, so it fills the window without stretching.
    // The height leaves room for the words under it (gallery.css), so the box
    // stays within the window.
    img.style.width = `min(86vw, calc((88vh - 3.25rem) * ${file.width / file.height}))`;
    dialog.querySelector<HTMLElement>(".delete")!.hidden = !file.isDeletable;
    void this.showWords(tile, file.name);
    dialog.showModal();
  }

  /** The picture's search words under it, each a search; none, nothing. */
  async showWords(tile: HTMLElement, name: string) {
    const nav = this.dialog!.querySelector<HTMLElement>(".words")!;
    nav.hidden = true;
    nav.replaceChildren();
    let words: string[];
    try {
      words = await api<string[]>(
        `/lgtm/images/${encodeURIComponent(name)}/tags`,
      );
    } catch {
      // Only a help, so a failure leaves it out rather than toasting.
      return;
    }
    // Another picture may have opened meanwhile.
    if (this.previewing !== tile || words.length === 0) return;
    nav.replaceChildren(...words.map(wordLink));
    window.htmx?.process(nav);
    nav.hidden = false;
  }

  wireDialog() {
    const dialog = this.dialog;
    if (!dialog) return;
    const name = () => (this.previewing ? fileOf(this.previewing).name : "");
    dialog.querySelector(".copy")!.addEventListener("click", (e) => {
      e.stopPropagation();
      void copyAndReport(lgtmImgTag(name()));
      dialog.close();
    });
    wireDelete(
      dialog.querySelector<HTMLButtonElement>(".delete")!,
      name,
      () => {
        this.remove(name());
        dialog.close();
      },
    );
    // A word leads to its search (htmx swaps the page); the preview goes first.
    dialog.querySelector(".words")!.addEventListener("click", (e) => {
      if ((e.target as Element).closest("a")) dialog.close();
    });
    dialog.querySelector(".back button")!.addEventListener("click", (e) => {
      e.preventDefault();
      dialog.close();
    });
  }

  remove(name: string) {
    if (selected.delete(name)) changed();
    for (const t of this.items()) if (t.dataset.name === name) t.remove();
    showEmpty();
  }

  async loadMore(observer: IntersectionObserver, sentinel: HTMLElement) {
    if (this.isGetting || this.isDone) return;
    this.isGetting = true;
    const have = this.items();
    // A row asks only for what is left below its cap, so it never runs past it.
    const limit = this.strip
      ? Math.min(PER_PAGE, STRIP_MAX - have.length)
      : PER_PAGE;
    const d = this.tiles.dataset;
    let page: File[];
    try {
      page = await api<File[]>(
        `/lgtm/images?offset=${have.length}&limit=${limit}&find=${d.find}&folder=${d.folder ?? ""}&group=${d.group ?? ""}&scene=${d.scene ?? ""}&q=${encodeURIComponent(d.q ?? "")}`,
      );
    } catch (e) {
      // Stops here; scrolling back to the end tries again.
      setError(`続きを読み込めませんでした: ${(e as Error).message}`);
      this.isGetting = false;
      return;
    }
    // An upload meanwhile shifts rows down, so drop repeats of what we have.
    const names = new Set(have.map((t) => t.dataset.name));
    const end = this.strip ? sentinel : this.template;
    let i = have.length;
    for (const f of page)
      if (!names.has(f.name)) {
        const tile = this.make(f, i++);
        this.tiles.insertBefore(tile, end);
        this.wire(tile);
      }
    this.isDone =
      page.length < limit || (this.strip && this.items().length >= STRIP_MAX);
    this.isGetting = false;
    this.showTicks();
    // Still intersecting after a short page fires nothing, so look again.
    if (!this.isDone) {
      observer.unobserve(sentinel);
      observer.observe(sentinel);
    }
  }

  showTicks() {
    this.tiles.classList.toggle("selecting", selected.size > 0);
    for (const tile of this.items()) {
      const ticked = selected.has(tile.dataset.name ?? "");
      tile.classList.toggle("ticked", ticked);
      const check = tile.querySelector(".check");
      check?.setAttribute("aria-checked", String(ticked));
      if (check)
        tile
          .querySelector(".pic")!
          .setAttribute(
            "aria-label",
            selected.size > 0
              ? ticked
                ? "選ぶのをやめる"
                : "選ぶ"
              : "画像タグをコピー",
          );
    }
  }
}

/** A search for the word, as the header's search box makes it. */
export function wordLink(word: string): HTMLAnchorElement {
  const a = document.createElement("a");
  a.className = "chip";
  a.href = `/?q=${encodeURIComponent(word)}`;
  a.textContent = word;
  return a;
}

/** The tick and its words, as the copied badge shows them. */
function tickContent(): Node[] {
  const t = document.querySelector<HTMLTemplateElement>("template[data-tick]");
  return t ? [...t.content.cloneNode(true).childNodes] : [];
}

// One move request takes at most MOVE_MAX, so ticking stops there.
function toggle(name: string) {
  if (selected.has(name)) selected.delete(name);
  else if (selected.size >= MOVE_MAX)
    setMessage(`一度に選べるのは${MOVE_MAX}枚までです`);
  else selected.add(name);
  changed();
}

/** Ticks every own image loaded so far, up to MOVE_MAX. */
export function selectAll() {
  for (const g of galleries)
    for (const t of g.items()) {
      const f = fileOf(t);
      if (!f.isDeletable || selected.has(f.name)) continue;
      if (selected.size >= MOVE_MAX) {
        setMessage(`一度に選べるのは${MOVE_MAX}枚までです`);
        break;
      }
      selected.add(f.name);
    }
  changed();
}

export function clearSelection() {
  selected.clear();
  changed();
}

/** It cannot be undone, so the first click only arms it and any other click disarms it. */
function wireDelete(
  button: HTMLButtonElement,
  name: () => string,
  onDeleted: () => void,
) {
  const icon = button.innerHTML;
  const press = armOnce(button, (armed) => {
    button.classList.toggle("armed", armed);
    button.setAttribute("aria-label", armed ? "削除を確定" : "削除");
    button.title = armed ? "もう一度押すと削除" : "削除";
    button.innerHTML = armed ? `${icon}<span class="label">削除</span>` : icon;
  });
  button.addEventListener("click", async (e) => {
    e.stopPropagation();
    if (!press()) return;
    button.disabled = true;
    button.innerHTML = '<span class="spin"></span>';
    try {
      await postJson("/lgtm/delete", { fileName: name() });
      onDeleted();
      setMessage("画像削除完了");
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "削除できませんでした");
    } finally {
      button.disabled = false;
      button.innerHTML = icon;
    }
  });
}

/** /mine says why the space is empty once the last tile moves or goes. */
function showEmpty() {
  const empty = document.querySelector<HTMLElement>("[data-empty]");
  if (empty) empty.hidden = galleries.some((g) => g.items().length > 0);
}

/** The tiles leaving for another folder; set by folders.ts on /mine. */
let openMove: (files: File[]) => void = () => {};
export const setMoveOpener = (fn: (files: File[]) => void) => (openMove = fn);
/** Opens the move dialog for these, as a tile's own button does. */
export const moveFiles = (files: File[]) => openMove(files);

/** The ticked files, for the bar's move. */
export const selectedFiles = (): File[] =>
  galleries
    .flatMap((g) => g.items().map(fileOf))
    .filter((f) => selected.has(f.name));

/** After a move: tiles that no longer belong in the folder shown leave it. */
export function moved(names: Set<string>, to: number | null) {
  for (const name of names) selected.delete(name);
  for (const g of galleries) {
    const folder = g.tiles.dataset.folder ?? "";
    const stays =
      folder === "" ||
      (folder === "none" ? to === null : String(to) === folder);
    for (const t of g.items()) {
      if (!names.has(t.dataset.name ?? "")) continue;
      if (!stays) t.remove();
      else if (to === null) delete t.dataset.folder;
      else t.dataset.folder = String(to);
    }
  }
  changed();
  showEmpty();
}

/** Once per visit. A dialog's own Escape closes it; leave the ticks alone then. */
export function startGalleriesOnce() {
  window.addEventListener("keydown", (e) => {
    if (
      e.key === "Escape" &&
      selected.size > 0 &&
      !document.querySelector("dialog[open]")
    )
      clearSelection();
  });
}

/** Each page: the tiles are new elements, and nothing is ticked (a page come back to may have been left ticked). */
export function startGalleries() {
  galleries.length = 0;
  selected.clear();
  listener = () => {};
  openMove = () => {};
  for (const el of document.querySelectorAll<HTMLElement>("[data-gallery]"))
    galleries.push(new Gallery(el));
}
