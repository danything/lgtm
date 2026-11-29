<script lang="ts">
  import { SvelteSet } from "svelte/reactivity";

  import FolderBar from "#lib/components/FolderBar.svelte";
  import Gallery from "#lib/components/Gallery.svelte";

  import type { PageProps } from "./$types";

  let { data }: PageProps = $props();

  // Ticked tiles, moved together from the bar.
  const selected = new SvelteSet<string>();
  let gallery: Gallery | undefined = $state();

  // Counts follow moves here, without reloading the list being scrolled.
  let folders = $derived(data.folders);

  function moved(from: (number | null)[], to: number | null) {
    folders = folders.map((f) => ({
      ...f,
      images:
        f.images +
        (f.id === to ? from.length : 0) -
        from.filter((id) => id === f.id).length,
    }));
  }
</script>

<!-- 本人にしか中身がないので、検索に出さない -->
<svelte:head>
  <title>自分の画像｜LGTM</title>
  <meta name="robots" content="noindex" />
</svelte:head>

<div class="wrap">
  <FolderBar
    {folders}
    folder={data.folder}
    selected={selected.size}
    onSelectAll={() => gallery?.selectAll()}
    onMove={() => gallery?.moveSelected()}
    onClear={() => selected.clear()}
  />
  <!-- Gallery shows it, so moving or deleting the last tile still explains the space. -->
  <Gallery
    bind:this={gallery}
    {selected}
    fileNameList={data.images}
    userKey={data.wkey}
    find={true}
    {folders}
    folder={data.folder}
    onMoved={moved}
  >
    {#snippet empty()}
      <div class="muted empty">
        {#if data.folder === undefined}
          <!-- The one empty space a new account sees, so say how to fill it. -->
          <p class="strong">まだ画像がありません</p>
          <p class="next">
            上の「画像を追加」から選ぶか、Tenor等の画像をこのページに直接ドラッグ&amp;ドロップしてください。
          </p>
        {:else}
          <p class="strong">このフォルダには画像がありません</p>
          <p class="next">
            {data.folder === "none"
              ? "どのフォルダにも入っていない画像がここに出ます。"
              : "このフォルダを開いたまま画像を追加すると、ここに入ります。ほかの画像は、画像の右上のフォルダの印か、左上の丸で選んでまとめて移せます。"}
          </p>
        {/if}
      </div>
    {/snippet}
  </Gallery>
</div>

<style>
  /* 帯 (FolderBar) も同じ幅だけ横にはみ出して塗る */
  .wrap {
    --wrap-pad: 0.75rem;
    padding-inline: var(--wrap-pad);
  }
  @media (min-width: 640px) {
    .wrap {
      --wrap-pad: 1rem;
    }
  }
  .empty {
    padding-block: 2rem;
    animation: ui-rise 480ms var(--ui-ease-out) both;
  }
  .strong {
    font-weight: 700;
  }
  .next {
    margin-top: 0.25rem;
  }
</style>
