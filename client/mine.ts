// /mine: the folder bar (FolderBar.svelte) and the move dialog (MoveDialog.svelte).
import { api, armOnce, postJson } from "./api.ts";
import {
  clearSelection,
  type File,
  moved,
  moveFiles,
  onSelect,
  selectAll,
  selected,
  selectedFiles,
  setMoveOpener,
} from "./gallery.ts";
import { go, refresh } from "./nav.ts";
import { setError, setMessage } from "./toast.ts";

/** Folder ids as the chips have them; null is 未分類. */
type Id = number | null;

function moveDialog(dialog: HTMLDialogElement) {
  let targets: File[] = [];
  const buttons = [
    ...dialog.querySelectorAll<HTMLButtonElement>("button[data-to]"),
  ];
  const idOf = (b: HTMLButtonElement): Id =>
    b.dataset.to ? Number(b.dataset.to) : null;
  const nameOf = (id: Id) =>
    buttons.find((b) => idOf(b) === id)?.firstChild?.textContent?.trim() ??
    "未分類";

  setMoveOpener((files) => {
    targets = files;
    dialog.querySelector("h2")!.textContent =
      files.length > 1 ? `${files.length}枚をフォルダへ移す` : "フォルダへ移す";
    // Marked only when every image is already there.
    const first = files[0]?.folderId ?? null;
    const here =
      files.length > 0 && files.every((f) => (f.folderId ?? null) === first)
        ? first
        : undefined;
    for (const b of buttons) {
      const on = idOf(b) === here;
      b.classList.toggle("on", on);
      b.setAttribute("aria-current", String(on));
      b.querySelector(".here")?.remove();
      if (on)
        b.insertAdjacentHTML(
          "beforeend",
          '<span class="muted small here">いまここ</span>',
        );
    }
    dialog.showModal();
  });

  for (const b of buttons)
    b.addEventListener("click", async () => {
      const to = idOf(b);
      const going = targets.filter((t) => (t.folderId ?? null) !== to);
      if (going.length === 0) return dialog.close();
      for (const x of buttons) x.disabled = true;
      try {
        const { moved: count } = await postJson<{ moved: number }>(
          "/lgtm/move",
          { fileNames: going.map((t) => t.name), folderId: to },
        );
        dialog.close();
        if (count !== going.length) {
          // Which ones stayed is unknown here, so the page asks the server again.
          setError(`${going.length}枚のうち${count}枚しか移せませんでした`);
          await refresh();
          return;
        }
        moved(new Set(going.map((t) => t.name)), to);
        // Counts follow moves here, without reloading the list being scrolled.
        for (const chip of document.querySelectorAll<HTMLElement>(
          "[data-folder-id]",
        )) {
          const id = Number(chip.dataset.folderId);
          const count = chip.querySelector(".count")!;
          count.textContent = String(
            Number(count.textContent) +
              (id === to ? going.length : 0) -
              going.filter((t) => t.folderId === id).length,
          );
        }
        const name = nameOf(to);
        setMessage(
          going.length > 1
            ? `${going.length}枚を「${name}」へ移しました`
            : `「${name}」へ移しました`,
        );
      } catch (e) {
        setError((e as Error).message);
      } finally {
        for (const x of buttons) x.disabled = false;
      }
    });
  dialog.querySelector(".back button")?.addEventListener("click", (e) => {
    e.preventDefault();
    dialog.close();
  });
}

function folderBar(bar: HTMLElement) {
  const picking = bar.querySelector<HTMLElement>(".picking")!;
  const nav = bar.querySelector<HTMLElement>("nav.bar")!;
  // While images are ticked, the bar acts on them.
  onSelect(() => {
    picking.hidden = selected.size === 0;
    nav.hidden = selected.size > 0;
    picking.querySelector(".picked")!.textContent =
      `${selected.size}枚を選択中`;
  });
  bar.querySelector("[data-pick-move]")!.addEventListener("click", () => {
    const files = selectedFiles();
    if (files.length > 0) moveFiles(files);
  });
  bar.querySelector("[data-pick-all]")!.addEventListener("click", selectAll);
  bar
    .querySelector("[data-pick-clear]")!
    .addEventListener("click", clearSelection);

  const current = bar.dataset.current
    ? { id: Number(bar.dataset.current), name: bar.dataset.currentName ?? "" }
    : undefined;
  const tools = document.querySelector<HTMLElement>("[data-folder-tools]");

  /** An inline form: shown in place of what opens it, gone on submit, やめる or Escape. */
  function form(
    which: "new" | "rename",
    opener: HTMLElement[],
    submit: (name: string) => Promise<void>,
  ) {
    const f = document.querySelector<HTMLFormElement>(
      `form[data-folder-form="${which}"]`,
    )!;
    const input = f.querySelector("input")!;
    const busy = f.querySelector<HTMLButtonElement>("button[type=submit]")!;
    const show = (on: boolean) => {
      f.hidden = !on;
      for (const o of opener) o.hidden = on;
      if (on) {
        input.value = which === "rename" ? (current?.name ?? "") : "";
        input.focus();
      }
    };
    opener[0]!.addEventListener("click", () => show(true));
    f.querySelector("[data-folder-cancel]")!.addEventListener("click", () =>
      show(false),
    );
    input.addEventListener("keydown", (e) => e.key === "Escape" && show(false));
    f.addEventListener("submit", async (e) => {
      e.preventDefault();
      busy.disabled = true;
      try {
        await submit(input.value);
        show(false);
      } catch (err) {
        setError((err as Error).message);
      } finally {
        busy.disabled = false;
      }
    });
  }

  form(
    "new",
    [bar.querySelector<HTMLElement>("[data-folder-new]")!],
    async (name) => {
      const made = await postJson<{ id: number; name: string }>(
        "/lgtm/folders",
        { name },
      );
      setMessage(`「${made.name}」を作りました`);
      await go(`/mine?folder=${made.id}`);
    },
  );
  if (!current || !tools) return;
  const rename = tools.querySelector<HTMLElement>("[data-folder-rename]")!;
  const del = tools.querySelector<HTMLButtonElement>("[data-folder-delete]")!;
  const note = tools.querySelector<HTMLElement>("[data-folder-note]")!;
  form("rename", [rename, del], async (name) => {
    await postJson(`/lgtm/folders/${current.id}`, { name }, "PATCH");
    setMessage("名前を変えました");
    await refresh();
  });
  // Deleting a folder is not undoable either, so it arms first.
  const press = armOnce(del, (armed) => {
    del.classList.toggle("armed", armed);
    del.textContent = armed ? "もう一度押すと削除" : "フォルダを削除";
    note.hidden = !armed;
  });
  del.addEventListener("click", async (e) => {
    e.stopPropagation();
    if (!press()) return;
    del.disabled = true;
    try {
      await api(`/lgtm/folders/${current.id}`, { method: "DELETE" });
      setMessage(`「${current.name}」を削除しました`);
      await go("/mine");
    } catch (err) {
      setError((err as Error).message);
    } finally {
      del.disabled = false;
    }
  });
}

export function startMine() {
  const dialog = document.querySelector<HTMLDialogElement>("dialog[data-move]");
  if (dialog) moveDialog(dialog);
  const bar = document.querySelector<HTMLElement>("[data-folder-bar]");
  if (bar) folderBar(bar);
}
