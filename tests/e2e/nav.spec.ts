/**
 * Moving between pages swaps the page in rather than loading it: the window's
 * own state lives on, the address and title follow, and back comes back.
 */
import { expect, test } from "@playwright/test";

const BASE_URL = process.env.BASE_URL ?? "http://localhost:3000";

test("links, search and back swap the page in", async ({ page }) => {
  const errors: string[] = [];
  page.on("pageerror", (e) => errors.push(e.message));
  await page.goto(BASE_URL);
  await page.waitForLoadState("networkidle");
  await page.evaluate(() => ((window as unknown as { mark: number }).mark = 1));
  const mark = () =>
    page.evaluate(() => (window as unknown as { mark?: number }).mark);

  await page.getByRole("link", { name: "すべて" }).click();
  await expect(page).toHaveURL(/group=all/);
  await expect(page.getByRole("link", { name: "すべて" })).toHaveClass(/on/);
  expect(await mark()).toBe(1);

  await page.locator("form.search input").fill("猫");
  await page.locator("form.search input").press("Enter");
  await expect(page).toHaveURL(/q=%E7%8C%AB/);
  await expect(page.locator("h2").first()).toContainText("「猫」");
  expect(await mark()).toBe(1);

  await page.goBack();
  await expect(page).toHaveURL(/group=all/);
  await page.goBack();
  await expect(page).toHaveURL(`${BASE_URL}/`);
  await expect(page).toHaveTitle(/LGTM画像ジェネレーター/);
  expect(await mark()).toBe(1);
  expect(errors).toEqual([]);
});
