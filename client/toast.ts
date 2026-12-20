// The toast at the bottom (Toast.svelte): messages stack newest first and all
// go together; errors stay up longer, as they usually say what to do next.
const SHOW = { info: 1500, error: 6000 };

let showTimer: ReturnType<typeof setTimeout> | undefined;
let clearTimer: ReturnType<typeof setTimeout> | undefined;

function say(text: string, error: boolean): void {
  const box = document.querySelector<HTMLElement>(".toast");
  if (!box) return;
  const msg = document.createElement("div");
  msg.className = error ? "msg error" : "msg";
  msg.textContent = text;
  box.prepend(msg);
  box.classList.remove("hide");
  const show = box.querySelector(".msg.error") ? SHOW.error : SHOW.info;
  clearTimeout(showTimer);
  clearTimeout(clearTimer);
  showTimer = setTimeout(() => box.classList.add("hide"), show);
  clearTimer = setTimeout(() => box.replaceChildren(), show + 500);
}

export const setMessage = (text: string) => say(text, false);
export const setError = (text: string) => say(text, true);
