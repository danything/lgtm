// The header's parts (ThemeToggle, SearchBox and Upload.svelte before).
import { copyText, lgtmImgTag } from "./clipboard.ts";
import { parseFolder } from "./folders.ts";
import { refresh } from "./page.ts";
import { setError, setMessage } from "./toast.ts";
import { uploadErrorMessage, uploadPictures } from "./upload.ts";

type Theme = "system" | "light" | "dark";
const NEXT: Record<Theme, Theme> = {
  system: "light",
  light: "dark",
  dark: "system",
};
const NAME: Record<Theme, string> = {
  system: "OSに合わせる",
  light: "ライト",
  dark: "ダーク",
};
const ICON: Record<Theme, string> = {
  light:
    '<circle cx="12" cy="12" r="4" /><path d="M12 2v2M12 20v2M4.93 4.93l1.41 1.41M17.66 17.66l1.41 1.41M2 12h2M20 12h2M4.93 19.07l1.41-1.41M17.66 6.34l1.41-1.41" />',
  dark: '<path d="M20.5 14.5A8.5 8.5 0 0 1 9.5 3.5a8.5 8.5 0 1 0 11 11Z" />',
  system:
    '<rect x="3" y="4" width="18" height="12" rx="2" /><path d="M8 20h8M12 16v4" />',
};

// Kept for the visit: a page fetched before a change still says the old one.
let theme: Theme | undefined;
/** Cycles OS → light → dark; a cookie, so the server paints <html> in it from the start. */
function themeToggle(button: HTMLButtonElement) {
  let now = (theme ??=
    (button.dataset.themeToggle as Theme | undefined) ?? "system");
  const show = () => {
    button.setAttribute(
      "aria-label",
      `テーマ: ${NAME[now]}（押すと${NAME[NEXT[now]]}）`,
    );
    button.title = `テーマ: ${NAME[now]}`;
    // A new svg each time, so its entrance plays again.
    const svg = button.querySelector("svg")!.cloneNode() as SVGElement;
    svg.innerHTML = ICON[now];
    button.querySelector("svg")!.replaceWith(svg);
  };
  show();
  button.addEventListener("click", () => {
    now = theme = NEXT[now];
    const root = document.documentElement;
    if (now === "system") root.removeAttribute("data-theme");
    else root.setAttribute("data-theme", now);
    // A year, Lax: it only decides colours. Three fixed words, nothing to escape.
    document.cookie = `theme=${now}; path=/; max-age=31536000; samesite=lax`;
    show();
  });
}

/** Narrow screens have no room for the box: the button opens it over the header. */
function searchBox(open: HTMLButtonElement, form: HTMLFormElement) {
  const input = form.querySelector("input")!;
  const set = (on: boolean) => {
    form.classList.toggle("open", on);
    open.setAttribute("aria-expanded", String(on));
  };
  open.addEventListener("click", () => {
    set(true);
    // After the box is shown, so the phone's keyboard comes up.
    queueMicrotask(() => input.focus());
  });
  form
    .querySelector("[data-search-close]")!
    .addEventListener("click", () => set(false));
  input.addEventListener("keydown", (e) => {
    if (e.key === "Escape") set(false);
  });
}

let busy = false;
/** The page's add button; null signed out, where a drop has nowhere to go. */
let current: { input: HTMLInputElement; button: HTMLButtonElement } | null =
  null;

/** Converts, uploads and copies the tags, then shows the page with the new tiles. */
async function send(files: FileList) {
  if (busy || !current) return;
  const { input, button } = current;
  const idle = button.innerHTML;
  busy = true;
  button.disabled = true;
  const progress = (p: number) => {
    button.innerHTML = `<span class="spin"></span><span class="label">生成中</span><span class="pct">${Math.floor(p * 100)}%</span>`;
  };
  progress(0);
  try {
    // Into the folder being looked at, if any.
    const folder =
      location.pathname === "/mine"
        ? parseFolder(new URLSearchParams(location.search).get("folder"))
        : undefined;
    const created = await uploadPictures(
      [...files],
      progress,
      typeof folder === "number" ? folder : undefined,
    );
    // The tag is what people came for, so it goes straight to the clipboard.
    const copied =
      created.length > 0 &&
      (await copyText(created.map(lgtmImgTag).join("\n")));
    setMessage(
      copied
        ? created.length > 1
          ? `${created.length}件コピーしました`
          : "コピーしました"
        : "画像生成完了",
    );
  } catch (e) {
    setError(uploadErrorMessage(e));
  } finally {
    refresh();
    input.value = "";
    busy = false;
    button.disabled = false;
    button.innerHTML = idle;
  }
}

/** Drops anywhere on the page, for the whole visit. */
function dropZone() {
  // dragenter/leave fire per element crossed, so count rather than toggle.
  let depth = 0;
  let veil: HTMLElement | undefined;
  const showVeil = () => {
    if (depth > 0 && !veil) {
      // The drop target is the whole window; pointer-events: none keeps it from eating the drop.
      veil = document.createElement("div");
      veil.dataset.c = "upload";
      veil.className = "veil";
      veil.innerHTML = '<div class="frame">ここにドロップ</div>';
      document.body.append(veil);
    } else if (depth <= 0 && veil) {
      veil.remove();
      veil = undefined;
    }
  };

  const hasFiles = (e: DragEvent) =>
    e.dataTransfer?.types.includes("Files") ?? false;
  document.addEventListener("dragenter", (e) => {
    if (hasFiles(e)) depth += 1;
    showVeil();
  });
  document.addEventListener("dragleave", (e) => {
    if (hasFiles(e)) depth -= 1;
    showVeil();
  });
  // Otherwise the browser opens the file instead.
  document.addEventListener("dragover", (e) => {
    if (hasFiles(e)) e.preventDefault();
  });
  document.addEventListener("drop", (e) => {
    depth = 0;
    showVeil();
    if (!hasFiles(e)) return;
    e.preventDefault();
    const files = e.dataTransfer?.files;
    if (files?.length) void send(files);
  });
}

/** Once per visit: what lives outside the swapped parts. */
export function startHeaderOnce() {
  dropZone();
}

/** Each page: the header's buttons are new elements after a swap (page.ts). */
export function startHeader() {
  const theme = document.querySelector<HTMLButtonElement>(
    "[data-theme-toggle]",
  );
  if (theme) themeToggle(theme);
  const open = document.querySelector<HTMLButtonElement>("[data-search-open]");
  const form = document.querySelector<HTMLFormElement>("form.search");
  if (open && form) searchBox(open, form);
  const input = document.querySelector<HTMLInputElement>("[data-upload]");
  const button = document.querySelector<HTMLButtonElement>(
    "[data-upload-button]",
  );
  current = input && button ? { input, button } : null;
  if (current) {
    button!.addEventListener("click", () => input!.click());
    input!.addEventListener("change", () => {
      if (input!.files?.length) void send(input!.files);
    });
  }
}
