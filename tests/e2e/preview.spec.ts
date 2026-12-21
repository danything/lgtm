/**
 * The preview shows the picture's search words, and a word searches for it.
 * Runs after group-upload.ts, whose picture got its words with its group;
 * a picture with none shows nothing there. BASE_URL defaults to localhost:3000.
 */
import { expect, test } from "@playwright/test";

const BASE_URL = process.env.BASE_URL ?? "http://localhost:3000";

test("the preview lists the picture's words, each a search", async ({
  page,
}) => {
  const errors: string[] = [];
  page.on("pageerror", (e) => errors.push(e.message));
  await page.goto(`${BASE_URL}/?group=all`);
  const tile = page.locator("[data-gallery] > .tile").first();
  test.skip((await tile.count()) === 0, "no picture uploaded");
  const name = await tile.getAttribute("data-name");
  const words = (await (
    await page.request.get(`${BASE_URL}/lgtm/images/${name}/tags`)
  ).json()) as string[];

  await tile.hover();
  await tile.locator(".preview").click();
  const dialog = page.locator("dialog[data-preview]");
  await expect(dialog).toBeVisible();
  const nav = dialog.getByRole("navigation", { name: "この画像の言葉" });
  if (words.length === 0) {
    await expect(nav).toBeHidden();
    return;
  }
  await expect(nav.getByRole("link")).toHaveText(words);

  await nav.getByRole("link", { name: words[0], exact: true }).click();
  await expect(page).toHaveURL(
    `${BASE_URL}/?q=${encodeURIComponent(words[0])}`,
  );
  await expect(dialog).toBeHidden();
  await expect(page.locator("h2").first()).toContainText(`「${words[0]}」`);
  expect(errors).toEqual([]);
});
