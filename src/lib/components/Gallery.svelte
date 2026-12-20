<script lang="ts" module>
  export type File = {
    name: string;
    isDeletable: boolean;
    width: number;
    height: number;
    folderId: number | null;
  };
</script>

<script lang="ts">
  import { type Snippet, untrack } from "svelte";
  import type { SvelteSet } from "svelte/reactivity";

  import { api } from "#lib/api.js";
  import { copyText, lgtmImgTag } from "#lib/clipboard.js";
  import {
    type Folder,
    type FolderFilter,
    folderParam,
    MOVE_MAX,
  } from "#lib/folders.js";
  import type { GroupKey, SceneKey } from "#lib/groups.js";
  import {
    FIRST_LIMIT,
    PER_PAGE,
    STRIP_LIMIT,
    STRIP_MAX,
  } from "#lib/paging.js";
  import { setError, setMessage } from "#lib/stores/toast.svelte.js";

  import CopyButton from "./CopyButton.svelte";
  import DeleteButton from "./DeleteButton.svelte";
  import MoveDialog from "./MoveDialog.svelte";
  import PreviewButton from "./PreviewButton.svelte";
  import "@sveti/blades/components/modal";

  let {
    fileNameList,
    userKey,
    find,
    folders,
    folder,
    onMoved,
    selected,
    empty,
    group,
    scene,
    q,
    strip = false,
  }: {
    fileNameList: File[];
    userKey?: string;
    find: boolean;
    /** Only on the owner's page, where images can be moved between them. */
    folders?: Folder[];
    folder?: FolderFilter;
    /** The folder each moved image left, and where they all went. */
    onMoved?: (from: (number | null)[], to: number | null) => void;
    /** Names ticked to move together; given only with folders. */
    selected?: SvelteSet<string>;
    /** Shown once nothing is left, including after the last tile moves or goes. */
    empty?: Snippet;
    /** Narrows the top page to one group. */
    group?: GroupKey;
    scene?: SceneKey;
    /** Words searched for: the tiles are the best matches first. */
    q?: string;
    /** One row that scrolls sideways and fetches more as it nears its end. */
    strip?: boolean;
  } = $props();

  let moveDialog: MoveDialog | undefined = $state();

  // While anything is ticked, a click on a picture ticks it instead of copying.
  const selecting = $derived((selected?.size ?? 0) > 0);

  // One move request takes at most MOVE_MAX, so ticking stops there.
  const full = () => (selected?.size ?? 0) >= MOVE_MAX;
  const sayFull = () => setMessage(`一度に選べるのは${MOVE_MAX}枚までです`);

  function toggle(name: string) {
    if (!selected) return;
    if (selected.has(name)) selected.delete(name);
    else if (full()) sayFull();
    else selected.add(name);
  }

  /** Ticks every own image loaded so far, up to MOVE_MAX. */
  export function selectAll() {
    for (const f of items) {
      if (!f.isDeletable || selected?.has(f.name)) continue;
      if (full()) {
        sayFull();
        return;
      }
      selected?.add(f.name);
    }
  }

  export function moveSelected() {
    moveDialog?.open(items.filter((f) => selected?.has(f.name)));
  }

  function onKeydown(event: KeyboardEvent) {
    // A dialog's own Escape closes it; leave the ticks alone then.
    if (
      event.key === "Escape" &&
      selecting &&
      !document.querySelector("dialog[open]")
    )
      selected?.clear();
  }

  function moved(
    moves: { name: string; folderId: number | null }[],
    to: number | null,
  ) {
    const names = new Set(moves.map((m) => m.name));
    for (const name of names) selected?.delete(name);
    // Leaves a filtered view they no longer belong in.
    const stays =
      folder === undefined || (folder === "none" ? to === null : to === folder);
    items = stays
      ? items.map((f) => (names.has(f.name) ? { ...f, folderId: to } : f))
      : items.filter((f) => !names.has(f.name));
    onMoved?.(
      moves.map((m) => m.folderId),
      to,
    );
  }

  // About the first screen on a desktop; the rest load lazily.
  const EAGER = 6;

  // Seeded once for SSR; the $effect below re-syncs on later prop changes.
  let items = $state<File[]>(untrack(() => fileNameList));
  // Not $state: nothing renders from them, and the effect resets them.
  let isGetting = false;
  // Bumped on reset so a fetch in flight cannot append to the new list.
  let generation = 0;
  let isDone = false;
  let sentinel: HTMLDivElement | undefined = $state();
  let tiles: HTMLDivElement | undefined = $state();
  let diaImage = $state<File>();
  // The tile just copied, which shows a tick for a moment.
  let copied = $state<string>();
  let copiedTimer: ReturnType<typeof setTimeout> | undefined;

  // Success shows on the tile; failure has nowhere there, so it toasts.
  async function copyTile(name: string) {
    if (!(await copyText(lgtmImgTag(name)))) {
      setError("コピーできませんでした");
      return;
    }
    copied = name;
    clearTimeout(copiedTimer);
    copiedTimer = setTimeout(() => (copied = undefined), 1200);
  }
  let dialog: HTMLDialogElement | undefined = $state();

  function onClickItem(file: File) {
    diaImage = file;
    dialog?.showModal();
  }
  function closeDialog() {
    dialog?.close();
  }

  // An image can finish before hydration, and a broken one never will.
  function markLoaded(img: HTMLImageElement) {
    const done = () => img.classList.add("loaded");
    if (img.complete) {
      done();
      return;
    }
    img.addEventListener("load", done, { once: true });
    img.addEventListener("error", done, { once: true });
  }

  function removeItem(fileName: string) {
    selected?.delete(fileName);
    items = items.filter((f) => f.name !== fileName);
  }

  async function loadMore(observer: IntersectionObserver) {
    if (isGetting || isDone) return;
    isGetting = true;
    const started = generation;
    // A row asks only for what is left below its cap, so it never runs past it.
    const limit = strip
      ? Math.min(PER_PAGE, STRIP_MAX - items.length)
      : PER_PAGE;
    let page: File[];
    try {
      page = await api<File[]>(
        `/lgtm/images?offset=${items.length}&limit=${limit}&find=${find}&folder=${folderParam(folder)}&group=${group ?? ""}&scene=${scene ?? ""}&q=${encodeURIComponent(q ?? "")}`,
      );
    } catch (e) {
      // Stops here; scrolling back to the end tries again.
      if (started === generation) {
        setError(`続きを読み込めませんでした: ${(e as Error).message}`);
        isGetting = false;
      }
      return;
    }
    if (started !== generation) return;
    // An upload meanwhile shifts rows down, so drop repeats of what we have.
    const have = new Set(items.map((f) => f.name));
    items = [...items, ...page.filter((f) => !have.has(f.name))];
    isDone = page.length < limit || (strip && items.length >= STRIP_MAX);
    isGetting = false;
    // Still intersecting after a short page fires nothing, so look again.
    if (!isDone && sentinel) {
      observer.unobserve(sentinel);
      observer.observe(sentinel);
    }
  }

  $effect(() => {
    items = [...fileNameList];
    // Another folder's list: ticks from the last one would move unseen images.
    untrack(() => selected?.clear());
    generation += 1;
    isGetting = false;
    isDone = fileNameList.length < (strip ? STRIP_LIMIT : FIRST_LIMIT);
    if (!sentinel) return;
    // Starts 800px early; at 300px a quick scroll outran the fetch. A row
    // watches its own sideways scroll, which the window's margin cannot reach.
    const observer = new IntersectionObserver(
      (entries) => {
        if (entries.some((e) => e.isIntersecting)) loadMore(observer);
      },
      strip
        ? { root: tiles, rootMargin: "0px 800px 0px 0px" }
        : { rootMargin: "0px 0px 800px 0px" },
    );
    observer.observe(sentinel);
    return () => observer.disconnect();
  });
</script>

{#if items.length === 0}
  {@render empty?.()}
{/if}
<svelte:window onkeydown={onKeydown} />
<!-- overflow は切らない (端のタイルのホバーの拡大が欠ける) -->
<div class={["tiles", { strip, selecting }]} bind:this={tiles}>
  {#each items as file, i (file.name)}
    {const canTick = $derived(!!selected && file.isDeletable)}
    {const ticked = $derived(selected?.has(file.name) ?? false)}
    <!-- The tile cannot be a <button>: the overlay buttons inside it would nest. -->
    <!-- --i staggers the entrance, restarting every 12 for appended pages. -->
    <div
      class={["tile", { ticked }]}
      style:--i={i % 12}
      style:aspect-ratio={strip ? `${file.width} / ${file.height}` : undefined}
    >
      <!-- The whole picture copies, the reason anyone is here. -->
      <button
        class="pic"
        aria-label={selecting && canTick
          ? ticked
            ? "選ぶのをやめる"
            : "選ぶ"
          : "画像タグをコピー"}
        onclick={() =>
          selecting && canTick ? toggle(file.name) : copyTile(file.name)}
        type="button"
      >
        <!-- The size up front keeps tiles from jumping when the bytes arrive. -->
        <img
          src={`/images/${file.name}`}
          alt="LGTM"
          width={file.width}
          height={file.height}
          loading={i < EAGER ? "eager" : "lazy"}
          decoding="async"
          {@attach markLoaded}
        />
      </button>
      <!-- Says what a click does, then that it worked, in the same place. -->
      <div class="center" aria-hidden="true">
        <div class={["badge", { done: copied === file.name }]}>
          {#key copied === file.name}
            <span class="say">
              {#if copied === file.name}
                <svg
                  class="tick"
                  xmlns="http://www.w3.org/2000/svg"
                  viewBox="0 0 24 24"
                  fill="none"
                  stroke="currentColor"
                  stroke-width="2.5"
                  stroke-linecap="round"
                  stroke-linejoin="round"
                >
                  <path d="m5 12.5 4.5 4.5L19 7.5" />
                </svg>
                <span class="text done-text">コピーしました</span>
              {:else}
                <svg
                  xmlns="http://www.w3.org/2000/svg"
                  fill="none"
                  viewBox="0 0 24 24"
                  stroke="currentColor"
                >
                  <path
                    stroke-width="2"
                    d="M15.666 3.888A2.25 2.25 0 0 0 13.5 2.25h-3c-1.03 0-1.9.693-2.166 1.638m7.332 0c.055.194.084.4.084.612v0a.75.75 0 0 1-.75.75H9a.75.75 0 0 1-.75-.75v0c0-.212.03-.418.084-.612m7.332 0c.646.049 1.288.11 1.927.184 1.1.128 1.907 1.077 1.907 2.185V19.5a2.25 2.25 0 0 1-2.25 2.25H6.75A2.25 2.25 0 0 1 4.5 19.5V6.257c0-1.108.806-2.057 1.907-2.185a48.208 48.208 0 0 1 1.927-.184"
                  />
                </svg>
                <span class="text">コピー</span>
              {/if}
            </span>
          {/key}
        </div>
      </div>
      {#if canTick}
        <!-- 左上の丸。押すとまとめて移す選びに入る -->
        <button
          type="button"
          class="on-media check"
          role="checkbox"
          aria-checked={ticked}
          aria-label="選ぶ"
          title="選ぶ"
          onclick={(e) => {
            e.stopPropagation();
            toggle(file.name);
          }}
        >
          <svg
            xmlns="http://www.w3.org/2000/svg"
            viewBox="0 0 24 24"
            fill="none"
            stroke-width="2"
            stroke-linecap="round"
            stroke-linejoin="round"
            aria-hidden="true"
          >
            <circle class="ring" cx="12" cy="12" r="9" />
            <path class="mark" d="m8 12.5 2.75 2.75L16 9.75" />
          </svg>
        </button>
      {/if}
      <!-- One row; an armed delete grows leftwards from the right edge. -->
      <div class="acts">
        {#if file.isDeletable && folders}
          <button
            type="button"
            class="on-media"
            aria-label="フォルダへ移す"
            title="フォルダへ移す"
            onclick={(e) => {
              e.stopPropagation();
              moveDialog?.open([file]);
            }}
          >
            <svg
              xmlns="http://www.w3.org/2000/svg"
              fill="none"
              viewBox="0 0 24 24"
              stroke="currentColor"
              aria-hidden="true"
            >
              <path
                stroke-linecap="round"
                stroke-linejoin="round"
                stroke-width="2"
                d="M3.75 9.776c.112-.017.227-.026.344-.026h15.812c.117 0 .232.009.344.026m-16.5 0a2.25 2.25 0 0 0-1.883 2.542l.857 6a2.25 2.25 0 0 0 2.227 1.932H19.05a2.25 2.25 0 0 0 2.227-1.932l.857-6a2.25 2.25 0 0 0-1.883-2.542m-16.5 0V6A2.25 2.25 0 0 1 6 3.75h3.879a1.5 1.5 0 0 1 1.06.44l2.122 2.12a1.5 1.5 0 0 0 1.06.44H18A2.25 2.25 0 0 1 20.25 9v.776"
              />
            </svg>
          </button>
        {/if}
        {#if file.isDeletable}
          <DeleteButton
            fileName={file.name}
            onDeleted={() => removeItem(file.name)}
          />
        {/if}
        <PreviewButton onOpen={() => onClickItem(file)} />
      </div>
    </div>
  {/each}
  {#if strip}
    <div class="end" bind:this={sentinel}></div>
  {/if}
</div>
{#if !strip}<div bind:this={sentinel}></div>{/if}
{#if folders}
  <MoveDialog bind:this={moveDialog} {folders} onMoved={moved} />
{/if}
<dialog bind:this={dialog}>
  <!-- 既定の箱は 32rem で止まるので、画面まで伸ばす -->
  <div class="box">
    <div class="shot">
      {#if diaImage}
        <div class="acts">
          {#if diaImage.isDeletable}
            <DeleteButton
              fileName={diaImage.name}
              onDeleted={() => {
                if (diaImage) removeItem(diaImage.name);
                closeDialog();
              }}
            />
          {/if}
          <CopyButton
            text={() => lgtmImgTag(diaImage?.name ?? "")}
            onClick={closeDialog}
          />
        </div>
        <!-- Width from the proportions, so it fills the window without stretching. -->
        <img
          src={`/images/${diaImage.name}`}
          alt="LGTM"
          width={diaImage.width}
          height={diaImage.height}
          style={`width: min(86vw, calc(88vh * ${diaImage.width / diaImage.height}))`}
        />
      {:else}
        <div class="blank"></div>
      {/if}
    </div>
  </div>
  <form method="dialog" class="back">
    <button type="button" onclick={closeDialog}>close</button>
  </form>
</dialog>

<style>
  /* 画像の上の操作は塗らず、消えていく影に白で置く (denpa の docs/design.md「映像の上の操作」) */

  /* ---- 一覧 ---- */
  .tiles {
    display: flex;
    flex-wrap: wrap;
    gap: 0.5rem;
    /* 上の帯との間もタイル同士の間と同じ幅にする */
    padding-block: 0.5rem;
  }
  /*
   * トップのグループの段。横に流し、続きは端に近づくと読む。左右は親の余白
   * (--wrap-pad) を戻して画面の端まで流し、止まる位置と頭は見出しにそろえる
   */
  .tiles.strip {
    flex-wrap: nowrap;
    margin-inline: calc(-1 * var(--wrap-pad, 0px));
    overflow-x: auto;
    overscroll-behavior-x: contain;
    scroll-padding-inline: var(--wrap-pad, 0px);
    scroll-snap-type: x proximity;
    scrollbar-width: thin;
    padding: 0 var(--wrap-pad, 0px) 0.5rem;
  }
  .strip .tile {
    flex: 0 0 auto;
    height: 9.5rem;
    scroll-snap-align: start;
  }
  /* 続きを読む合図。幅は無いのと同じ */
  .end {
    flex: 0 0 1px;
    margin-inline-start: -0.5rem;
  }
  .tile {
    position: relative;
    flex-grow: 1;
    max-width: 32rem;
    height: 14rem;
    overflow: hidden;
    border-radius: var(--ui-radius-lg);
    background: var(--ui-subtle);
    /* 下からふわっと、少しずつずらして並ぶ */
    animation: ui-rise 520ms var(--ui-ease-out) both;
    animation-delay: calc(var(--i, 0) * 45ms);
  }
  /* 読み込み中は光の筋が流れる */
  .tile::before {
    position: absolute;
    inset: 0;
    background: linear-gradient(
      100deg,
      transparent 30%,
      var(--ui-sweep) 50%,
      transparent 70%
    );
    content: "";
    animation: ui-shine 1.6s linear infinite;
    pointer-events: none;
  }
  .tile:has(img:global(.loaded))::before {
    display: none;
  }
  /* 画像そのものがボタン。ボタンらしい地・影・形は要らない */
  .pic {
    --pico-background-color: transparent;
    --pico-box-shadow: none;
    display: block;
    width: 100%;
    height: 100%;
    border-radius: 0;
    padding: 0;
    cursor: pointer;
  }
  .pic:active {
    transform: none;
  }
  /* 届いたら少し縮みながら浮かび上がる。乗せるとゆっくり寄る */
  .pic img {
    width: 100%;
    height: 100%;
    object-fit: cover;
    opacity: 0;
    transform: scale(1.04);
    transition:
      opacity 360ms var(--ui-ease-out),
      transform 600ms var(--ui-ease-out);
  }
  .pic img:global(.loaded) {
    opacity: 1;
    transform: none;
  }
  @media (hover: hover) {
    .tile:hover .pic img:global(.loaded) {
      transform: scale(1.035);
    }
  }
  /* キーボードで触っているタイルは、角に沿った外側の線 (切れないよう内側に引く) */
  .pic:focus-visible {
    outline-offset: -2px;
    border-radius: var(--ui-radius-lg);
  }

  /* 右上の操作。裏に上から消えていく影を敷く */
  .acts {
    display: flex;
    position: absolute;
    inset: 0 0 auto;
    justify-content: flex-end;
    gap: 0.125rem;
    background: linear-gradient(var(--ui-media-shade), transparent);
    padding: 0.375rem 0.375rem 1.5rem;
    pointer-events: none;
    transition: opacity var(--ui-duration) var(--ui-ease);
  }
  .acts > :global(*) {
    pointer-events: auto;
  }
  /* 画像が来るまでは影を敷かない (地の色の上に黒い帯だけが乗って見える) */
  .tile:has(img:not(:global(.loaded))) .acts {
    background: none;
  }
  /* 真ん中のカプセル。乗せると「コピー」、押すと同じ場所で「✓ コピーしました」 */
  /* 層の幅で字の長さを選ぶ。タイルそのものを入れ物にすると幅が潰れる */
  .center {
    display: grid;
    position: absolute;
    inset: 0;
    place-items: center;
    padding-inline: 0.5rem;
    pointer-events: none;
    container-type: inline-size;
  }
  .badge {
    max-width: 100%;
    border-radius: var(--ui-radius-full);
    background: var(--ui-pop);
    box-shadow: var(--ui-shadow-pop);
    padding: 0.5rem 1rem;
    color: var(--ui-fg);
    font-size: var(--ui-text-sm);
    font-weight: 700;
    white-space: nowrap;
    opacity: 0;
    scale: 0.94;
    transition:
      opacity 200ms var(--ui-ease),
      scale 260ms var(--ui-ease-out);
  }
  .badge.done {
    opacity: 1;
    scale: 1;
  }
  /* 字が入れ替わるときは、中身だけが小さく膨らんで現れる */
  .say {
    display: flex;
    align-items: center;
    gap: 0.4rem;
    animation: ui-pop 240ms var(--ui-ease-out) both;
  }
  .say svg {
    flex-shrink: 0;
    width: 1.125rem;
    height: 1.125rem;
  }
  /* 狭いタイルでは字を落として印だけにする */
  @container (max-width: 11rem) {
    .done-text {
      display: none;
    }
  }
  @container (max-width: 7rem) {
    .text {
      display: none;
    }
    .badge {
      padding-inline: 0.5rem;
    }
  }
  /* できた印は主の色で、線を描くように現れる */
  .tick {
    color: var(--pico-primary);
    stroke-dasharray: 24;
    animation: badge-tick 360ms var(--ui-ease-out) 60ms both;
  }
  @keyframes badge-tick {
    from {
      stroke-dashoffset: 24;
    }
    to {
      stroke-dashoffset: 0;
    }
  }
  @media (hover: hover) {
    .acts {
      opacity: 0;
    }
    /* 確定待ちの削除は、指を離しても見えたままにする */
    .tile:is(:hover, :focus-within) .acts,
    .tile .acts:has(:global(.armed)) {
      opacity: 1;
    }
    .tile:hover .badge {
      opacity: 1;
      scale: 1;
    }
  }

  /* ---- まとめて移すための選び ---- */
  /* 左上の丸。触れる画面では常に、マウスでは乗せたときと選んでいる間に見せる */
  .check {
    z-index: 1;
    position: absolute;
    top: 0.375rem;
    left: 0.375rem;
    transition: opacity var(--ui-duration) var(--ui-ease);
  }
  .check .ring {
    fill: rgb(0 0 0 / 0.2);
    stroke: var(--ui-on-media);
    transition: fill var(--ui-duration) var(--ui-ease);
  }
  .check .mark {
    stroke: var(--ui-on-media);
    stroke-dasharray: 12;
    stroke-dashoffset: 12;
    transition: stroke-dashoffset 220ms var(--ui-ease-out);
  }
  .check[aria-checked="true"] .ring {
    fill: var(--pico-primary);
  }
  .check[aria-checked="true"] .mark {
    stroke-dashoffset: 0;
  }
  @media (hover: hover) {
    .check {
      opacity: 0;
    }
    .tile:is(:hover, :focus-within) .check,
    .selecting .check {
      opacity: 1;
    }
  }
  /* 選んでいる間は、押すと選ぶだけ。コピーや移す・消すの印は隠す */
  .selecting .acts,
  .selecting .center {
    display: none;
  }
  .selecting .pic {
    cursor: default;
  }
  /* 選んだ画像は主の色の地の上で一回り縮む */
  .tile.ticked {
    background: color-mix(in srgb, var(--pico-primary) 35%, var(--ui-subtle));
  }
  .tile.ticked .pic img:global(.loaded) {
    border-radius: var(--ui-radius);
    scale: 0.88;
  }
  .pic img {
    transition-property: opacity, transform, scale;
  }
  @media (hover: hover) {
    .selecting .tile:hover .pic img:global(.loaded) {
      transform: none;
    }
  }

  /* 動きを減らす設定では、寄る・縮む動きも付けない (app.css が時間を 0 にする) */
  @media (prefers-reduced-motion: reduce) {
    .pic img,
    .tile:hover .pic img:global(.loaded) {
      transform: none;
    }
  }

  /* ---- 拡大表示 ---- */
  /* ダイアログは面と影だけ。後ろの幕はぼかさない */
  dialog {
    --pico-modal-overlay-background-color: var(--ui-backdrop);
    --pico-modal-overlay-backdrop-filter: none;
    backdrop-filter: none;
  }
  /* 開くと幕がふわっと暗くなり、箱が少し小さいところから膨らんで出る */
  dialog[open] {
    animation: ui-fade 200ms var(--ui-ease) both;
  }
  dialog[open] .box {
    animation: ui-pop 280ms var(--ui-ease-out) both;
  }
  .box {
    z-index: 1;
    position: relative;
    width: auto;
    max-width: 92vw;
    border-radius: var(--ui-radius-lg);
    background: var(--ui-surface);
    box-shadow: var(--ui-shadow-pop);
    padding: 0.5rem;
  }
  .shot {
    position: relative;
    overflow: hidden;
    border-radius: var(--ui-radius);
  }
  .shot .acts {
    opacity: 1;
  }
  @media (hover: hover) {
    .shot .acts {
      opacity: 0;
    }
    .shot:is(:hover, :focus-within) .acts,
    .shot .acts:has(:global(.armed)) {
      opacity: 1;
    }
  }
  .shot img {
    display: block;
    max-width: 86vw;
    max-height: 88vh;
    height: auto;
  }
  .blank {
    width: 100%;
    height: 100%;
    border-radius: var(--ui-radius);
    background: var(--ui-subtle);
  }
  /* 箱の外をクリックすると閉じる。全面に敷いた透明なボタンがその当たり判定 */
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
    padding: 0;
    color: transparent;
    cursor: pointer;
  }
  .back button:active {
    transform: none;
  }
</style>
