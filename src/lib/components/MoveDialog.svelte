<script lang="ts">
  import { invalidateAll } from "$app/navigation";

  import { postJson } from "#lib/api.js";
  import type { Folder } from "#lib/folders.js";
  import { setError, setMessage } from "#lib/stores/toast.svelte.js";

  type Target = { name: string; folderId: number | null };

  let {
    folders,
    onMoved,
  }: {
    folders: Folder[];
    /** The images that changed folder, with the folder each left. */
    onMoved: (moves: Target[], to: number | null) => void;
  } = $props();

  let dialog: HTMLDialogElement | undefined = $state();
  let targets = $state<Target[]>([]);
  let busy = $state(false);

  // Marked only when every image is already there.
  const here = $derived.by(() => {
    const first = targets[0]?.folderId;
    return targets.length > 0 && targets.every((t) => t.folderId === first)
      ? first
      : undefined;
  });

  export function open(files: Target[]) {
    targets = files;
    dialog?.showModal();
  }

  async function move(to: number | null) {
    const going = targets.filter((t) => t.folderId !== to);
    if (going.length === 0) {
      dialog?.close();
      return;
    }
    busy = true;
    try {
      const { moved } = await postJson<{ moved: number }>("/lgtm/move", {
        fileNames: going.map((t) => t.name),
        folderId: to,
      });
      dialog?.close();
      if (moved !== going.length) {
        // Which ones stayed is unknown here, so the page asks the server again.
        setError(`${going.length}枚のうち${moved}枚しか移せませんでした`);
        await invalidateAll();
        return;
      }
      onMoved(going, to);
      const name = folders.find((f) => f.id === to)?.name ?? "未分類";
      setMessage(
        going.length > 1
          ? `${going.length}枚を「${name}」へ移しました`
          : `「${name}」へ移しました`,
      );
    } catch (e) {
      setError((e as Error).message);
    } finally {
      busy = false;
    }
  }

  const choices = $derived([
    { id: null, name: "未分類" },
    ...folders.map(({ id, name }) => ({ id: id as number | null, name })),
  ]);
</script>

<dialog bind:this={dialog} aria-labelledby="move-title">
  <div class="box">
    <h2 id="move-title">
      {targets.length > 1
        ? `${targets.length}枚をフォルダへ移す`
        : "フォルダへ移す"}
    </h2>
    {#if folders.length === 0}
      <p class="muted small">
        フォルダがまだありません。上の「＋ フォルダ」から作れます。
      </p>
    {/if}
    <ul>
      {#each choices as c (c.id)}
        <li>
          <button
            type="button"
            class="ghost"
            class:on={c.id === here}
            aria-current={c.id === here}
            disabled={busy}
            onclick={() => move(c.id)}
          >
            {c.name}
            {#if c.id === here}<span class="muted small">いまここ</span>{/if}
          </button>
        </li>
      {/each}
    </ul>
  </div>
  <form method="dialog" class="back">
    <button type="submit" aria-label="閉じる">閉じる</button>
  </form>
</dialog>

<style>
  dialog {
    --pico-modal-overlay-background-color: var(--ui-backdrop);
    --pico-modal-overlay-backdrop-filter: none;
    backdrop-filter: none;
  }
  dialog[open] {
    animation: ui-fade 200ms var(--ui-ease) both;
  }
  dialog[open] .box {
    animation: ui-pop 280ms var(--ui-ease-out) both;
  }
  .box {
    z-index: 1;
    position: relative;
    width: min(22rem, 92vw);
    max-height: 80vh;
    overflow-y: auto;
    border-radius: var(--ui-radius-lg);
    background: var(--ui-surface);
    box-shadow: var(--ui-shadow-pop);
    padding: 1rem;
  }
  h2 {
    margin-bottom: 0.5rem;
    font-size: 1rem;
  }
  ul {
    margin: 0;
    padding: 0;
    list-style: none;
  }
  li {
    list-style: none;
  }
  li button {
    justify-content: space-between;
    width: 100%;
    font-weight: 400;
  }
  li button.on {
    color: var(--ui-primary-text);
    font-weight: 700;
  }
  /* 箱の外のクリックで閉じる、全面の透明なボタン */
  .back {
    position: absolute;
    inset: 0;
    margin: 0;
  }
  .back button {
    --pico-background-color: transparent;
    --pico-box-shadow: none;
    width: 100%;
    height: 100%;
    border-radius: 0;
    color: transparent;
    cursor: pointer;
  }
</style>
