import { expect, test, type Locator, type Page } from "@playwright/test";

// The auth flow that broke twice: first admin, a user with a temporary password,
// the forced change, a change from the menu, then sign-in with the newest password only.

const ADMIN = { username: "admin", password: "e2e-admin-password-0001" };
const OPERATOR = "operator";
const FIRST_PASSWORD = "e2e-operator-first-password";
const SECOND_PASSWORD = "e2e-operator-second-password";
const WRONG_CREDENTIALS = "wrong username or password";

// Each test opens its own browser context; they share the users the earlier ones created.
test.describe.configure({ mode: "serial" });
test.use({ permissions: ["clipboard-read", "clipboard-write"] });

let temporaryPassword = "";

async function signIn(page: Page, username: string, password: string): Promise<void> {
  await page.goto("/login");
  await page.getByLabel("Username", { exact: true }).fill(username);
  await page.getByLabel("Password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
}

function accountButton(page: Page, username: string, role: string): Locator {
  return page.getByRole("button", { name: `Account: ${username}, ${role}` });
}

async function signInAsAdmin(page: Page): Promise<void> {
  await signIn(page, ADMIN.username, ADMIN.password);
  await expect(accountButton(page, ADMIN.username, "Admin")).toBeVisible();
}

/** Adds a user in Settings and leaves the dialog with its temporary password open. */
async function addUser(page: Page, username: string, role: string): Promise<string> {
  await page.goto("/settings");
  await page.locator("#new-user-name").fill(username);
  await page.locator("#new-user-role").selectOption(role);
  await page.getByRole("button", { name: "Add user" }).click();
  const field = page.getByRole("textbox", { name: "Temporary password" });
  await expect(field).not.toHaveValue("");
  return field.inputValue();
}

async function fillNewPassword(scope: Page | Locator, password: string): Promise<void> {
  await scope.getByLabel("New password", { exact: true }).fill(password);
  await scope.getByLabel("Confirm the password", { exact: true }).fill(password);
}

test.beforeAll(async ({ playwright, baseURL }) => {
  const code = process.env["PRESENCE_SETUP_CODE"];
  if (baseURL === undefined || code === undefined) {
    throw new Error("baseURL or the backend's setup code is missing: see playwright.config.ts");
  }
  // Writes must come from the same origin (frontend/lib/request-guard.ts).
  const api = await playwright.request.newContext({
    baseURL,
    extraHTTPHeaders: { Origin: baseURL },
  });
  expect((await api.post("/auth/bootstrap", { data: { code, ...ADMIN } })).status()).toBe(200);
  expect((await api.post("/api/setup/disclaimer")).status()).toBe(200);
  expect((await api.post("/api/setup/complete")).status()).toBe(200);
  await api.dispose();
});

test("an admin adds an operator and copies the temporary password", async ({ page }) => {
  await signInAsAdmin(page);

  temporaryPassword = await addUser(page, OPERATOR, "Operator");
  await page.getByRole("button", { name: "Copy", exact: true }).click();

  await expect(page.getByRole("button", { name: "Copied", exact: true })).toBeVisible();
  expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(temporaryPassword);
});

test("Copy works without the async clipboard API, as over plain HTTP", async ({ page }) => {
  await page.addInitScript(() => {
    Object.defineProperty(navigator, "clipboard", { value: undefined });
  });
  await signInAsAdmin(page);
  const password = await addUser(page, "second-operator", "Operator");

  await page.getByRole("button", { name: "Copy", exact: true }).click();

  await expect(page.getByRole("button", { name: "Copied", exact: true })).toBeVisible();
  // Another page of the same browser still has the clipboard API to read what execCommand copied.
  const reader = await page.context().newPage();
  await reader.goto("/login");
  expect(await reader.evaluate(() => navigator.clipboard.readText())).toBe(password);
});

test("an operator replaces the temporary password, then changes it from the menu", async ({
  page,
}) => {
  await signIn(page, OPERATOR, temporaryPassword);

  await test.step("forced change asks for the temporary password", async () => {
    await expect(page.getByRole("heading", { name: "Choose your password" })).toBeVisible();
    const temporary = page.getByLabel("Temporary password", { exact: true });
    await temporary.fill(temporaryPassword);
    await page.locator('button[aria-controls="current-password"]').click();
    await expect(temporary).toHaveAttribute("type", "text");
    await fillNewPassword(page, FIRST_PASSWORD);
    await page.getByRole("button", { name: "Change password" }).click();
    await expect(accountButton(page, OPERATOR, "Operator")).toBeVisible();
  });

  await test.step("change from the user menu keeps the session", async () => {
    await accountButton(page, OPERATOR, "Operator").click();
    await page.getByRole("menuitem", { name: "Change password" }).click();
    const dialog = page.getByRole("dialog", { name: "Change password" });
    await dialog.getByLabel("Current password", { exact: true }).fill(FIRST_PASSWORD);
    await fillNewPassword(dialog, SECOND_PASSWORD);
    await dialog.getByRole("button", { name: "Change password" }).click();
    await expect(dialog).toBeHidden();

    await page.reload();
    await expect(accountButton(page, OPERATOR, "Operator")).toBeVisible();
  });
});

test("the previous password no longer signs in", async ({ page }) => {
  await signIn(page, OPERATOR, FIRST_PASSWORD);

  await expect(page.getByText(WRONG_CREDENTIALS)).toBeVisible();
});

test("the newest password signs in", async ({ page }) => {
  await signIn(page, OPERATOR, SECOND_PASSWORD);

  await expect(accountButton(page, OPERATOR, "Operator")).toBeVisible();
});
