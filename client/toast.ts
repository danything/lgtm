// The toast at the bottom (Toast.svelte): messages stack newest first and all
// go together; errors stay up longer, as they usually say what to do next.
const SHOW = { info: 1500, error: 6000 };

const box = document.createElement("div");
box.className = "toast";
box.dataset.c = "toast";
box.role = "status";
box.ariaLive = "polite";
// Outside <body>, which sutto matches to the server's HTML, so a message
// outlives the move or refresh that follows it.
document.documentElement.append(box);

let showTimer: ReturnType<typeof setTimeout> | undefined;
let clearTimer: ReturnType<typeof setTimeout> | undefined;

function say(text: string, error: boolean): void {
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
