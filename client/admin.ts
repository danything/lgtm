// /admin: grant or revoke admin, delete an account with its images.
import { api, armOnce } from "./api.ts";
import { refresh } from "./nav.ts";
import { setError, setMessage } from "./toast.ts";

export function startAdmin() {
  const page = document.querySelector<HTMLElement>("[data-admin]");
  if (!page) return;
  const buttons = () => [
    ...page.querySelectorAll<HTMLButtonElement>("tr[data-user] button"),
  ];

  async function send(
    button: HTMLButtonElement,
    init: RequestInit,
    ok: (r: { images?: number }) => string,
  ) {
    for (const b of buttons()) b.disabled = true;
    button.insertAdjacentHTML("afterbegin", '<span class="spin"></span>');
    try {
      setMessage(
        ok(
          await api<{ images?: number }>("/api/admin", {
            headers: { "Content-Type": "application/json" },
            ...init,
          }),
        ),
      );
    } catch (e) {
      setError(e instanceof Error ? e.message : "変更できませんでした");
    } finally {
      await refresh();
    }
  }

  for (const row of page.querySelectorAll<HTMLElement>("tr[data-user]")) {
    const userKey = row.dataset.user!;
    const set = row.querySelector<HTMLButtonElement>("[data-admin-set]");
    set?.addEventListener("click", () => {
      const admin = set.dataset.adminSet === "true";
      void send(
        set,
        { method: "POST", body: JSON.stringify({ userKey, admin }) },
        () => (admin ? "管理者にしました" : "管理者を解除しました"),
      );
    });
    const del = row.querySelector<HTMLButtonElement>("[data-admin-delete]");
    if (!del) continue;
    // Takes the images too and cannot be undone: the first click only arms it.
    const press = armOnce(del, (armed) => {
      del.classList.toggle("outline", !armed);
      del.textContent = armed ? `画像${row.dataset.images}件ごと削除` : "削除";
    });
    del.addEventListener("click", (e) => {
      e.stopPropagation();
      if (press())
        void send(
          del,
          { method: "DELETE", body: JSON.stringify({ userKey }) },
          (r) => `削除しました (画像 ${r.images}件)`,
        );
    });
  }
}
