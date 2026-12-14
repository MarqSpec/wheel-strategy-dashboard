import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { http, HttpResponse } from "msw";
import { createRoutesStub } from "react-router";
import { describe, expect, it } from "vitest";

import { setApiKey } from "../api/client.ts";
import type { RuleSet } from "../api/rules.ts";
import { server } from "../test/server.ts";
import { syntheticKey } from "../test/syntheticKey.ts";
import { Rules, RulesError, RulesLoading } from "./Rules.tsx";
import { rulesAction, rulesLoader } from "./rulesData.ts";

// The Rules tab (FR-26) against MSW. Every rule set and figure is made up.

const KEY = syntheticKey("test-key", "abcdef0123");

function ruleSet(partial: Partial<RuleSet> & Pick<RuleSet, "id" | "name">): RuleSet {
  return {
    setId: partial.id,
    version: 1,
    rules: {
      entry: {
        minDaysToExpiry: 30,
        maxDaysToExpiry: 45,
        minDelta: 0.2,
        maxDelta: 0.3,
        minOpenInterest: 100,
        maxSpreadPercent: 10,
      },
      cutoffs: { profitTakePercent: 50, rollAtDaysToExpiry: 21, rollWhenStrikeTested: true, stopLossMultiple: 2 },
    },
    createdAt: "2026-12-01T15:00:00Z",
    archivedAt: null,
    ...partial,
  };
}

const defaultSet = ruleSet({ id: 1, name: "Default" });
const shortDated = ruleSet({
  id: 2,
  name: "Short dated",
  rules: {
    entry: {
      minDaysToExpiry: 14,
      maxDaysToExpiry: 21,
      minDelta: 0.15,
      maxDelta: 0.25,
      minOpenInterest: 200,
      maxSpreadPercent: 8,
    },
    cutoffs: { profitTakePercent: 60, rollAtDaysToExpiry: 7, rollWhenStrikeTested: false, stopLossMultiple: 1.5 },
  },
});
const oldWide = ruleSet({ id: 3, name: "Old wide", archivedAt: "2026-12-03T15:00:00Z" });

function renderRules() {
  const Stub = createRoutesStub([
    {
      path: "/rules",
      Component: Rules,
      loader: rulesLoader,
      action: rulesAction,
      ErrorBoundary: RulesError,
      HydrateFallback: RulesLoading,
    },
  ]);
  return render(<Stub initialEntries={["/rules"]} />);
}

interface Served {
  list?: RuleSet[][];
  write?: (path: string, body: unknown) => Response;
}

/** Serves the rule sets from a list that each successful write moves on to the next, and records what was posted. */
function serveRules({ list = [[defaultSet, shortDated, oldWide]], write }: Served = {}) {
  let step = 0;
  const posted: { path: string; body: unknown; query?: string }[] = [];
  const reads: string[] = [];
  server.use(
    http.get("/api/rules/", ({ request }) => {
      reads.push(new URL(request.url).search);
      return HttpResponse.json(list[Math.min(step, list.length - 1)]);
    }),
    http.post("/api/rules/*", async ({ request }) => {
      const path = new URL(request.url).pathname;
      const body: unknown = await request.json().catch(() => undefined);
      posted.push({ path, body });
      const answer = write?.(path, body);
      if (answer !== undefined) {
        return answer;
      }
      step++;
      return HttpResponse.json(defaultSet, { status: 201 });
    }),
  );
  return { posted, reads };
}

async function fill(user: ReturnType<typeof userEvent.setup>, form: HTMLElement, values: Record<string, string>) {
  for (const [label, value] of Object.entries(values)) {
    const input = within(form).getByLabelText(label);
    await user.clear(input);
    if (value !== "") {
      await user.type(input, value);
    }
  }
}

describe("Rules", () => {
  it("should ask for the API key when the API answers 401", async () => {
    server.use(http.get("/api/rules/", () => new HttpResponse(null, { status: 401 })));
    renderRules();

    expect(await screen.findByLabelText("API key")).toBeInTheDocument();
  });

  it("should say why when the key cannot read the rule sets", async () => {
    setApiKey(KEY);
    server.use(
      http.get("/api/rules/", () =>
        HttpResponse.json({ title: "Forbidden", status: 403, detail: "Forbidden: this key lacks positions:read." }, { status: 403 }),
      ),
    );
    renderRules();

    expect(await screen.findByRole("alert")).toHaveTextContent("Forbidden: this key lacks positions:read.");
  });

  it("should list the rule sets with their version and rules, archived ones apart, and offer no archive for Default", async () => {
    setApiKey(KEY);
    const { reads } = serveRules({ list: [[defaultSet, { ...shortDated, version: 2 }, oldWide]] });
    renderRules();

    const active = await screen.findByRole("region", { name: "Rule sets · 2" });
    const row = within(active).getByRole("row", { name: /Short dated/ });
    expect(within(row).getByText(/^v2/)).toBeInTheDocument();
    expect(within(row).getByText("DTE 14–21 · delta 0.15–0.25 · open interest ≥ 200 · spread ≤ 8%")).toBeInTheDocument();
    expect(
      within(row).getByText("profit-take 60% · roll at 7 DTE · strike tested off · stop 1.5× premium"),
    ).toBeInTheDocument();
    expect(within(row).getByRole("button", { name: "Archive" })).toBeInTheDocument();
    const defaultRow = within(active).getByRole("row", { name: /Default/ });
    expect(within(defaultRow).queryByRole("button", { name: "Archive" })).not.toBeInTheDocument();

    const archived = screen.getByRole("region", { name: "Archived · 1" });
    const archivedRow = within(archived).getByRole("row", { name: /Old wide/ });
    expect(within(archivedRow).queryByRole("button")).not.toBeInTheDocument();
    expect(reads).toEqual(["?archived=true"]);
  });

  it("should save a new rule set with every rule, starting from Default's, and list it once saved", async () => {
    setApiKey(KEY);
    const created = ruleSet({ id: 4, name: "Wide net" });
    const { posted } = serveRules({ list: [[defaultSet], [defaultSet, created]] });
    const user = userEvent.setup();
    renderRules();

    await user.click(await screen.findByRole("button", { name: "New rule set" }));
    const form = screen.getByRole("form", { name: "New rule set" });
    expect(within(form).getByLabelText("Lowest delta")).toHaveValue(0.2);
    await fill(user, form, { Name: "Wide net", "Highest delta": "0.4", "Stop at × premium": "3" });
    await user.click(within(form).getByLabelText("Roll when the strike is tested"));
    await user.click(within(form).getByRole("button", { name: "Save rule set" }));

    expect(await screen.findByRole("region", { name: "Rule sets · 2" })).toBeInTheDocument();
    // The form closes once the save is answered, a render after the list reloads.
    await waitFor(() => expect(screen.queryByRole("form", { name: "New rule set" })).not.toBeInTheDocument());
    expect(posted).toEqual([
      {
        path: "/api/rules/",
        body: {
          name: "Wide net",
          rules: {
            entry: {
              minDaysToExpiry: 30,
              maxDaysToExpiry: 45,
              minDelta: 0.2,
              maxDelta: 0.4,
              minOpenInterest: 100,
              maxSpreadPercent: 10,
            },
            cutoffs: { profitTakePercent: 50, rollAtDaysToExpiry: 21, rollWhenStrikeTested: false, stopLossMultiple: 3 },
          },
        },
      },
    ]);
  });

  it("should save an edit as the rule set's next version, saying the old one is kept", async () => {
    setApiKey(KEY);
    const edited = { ...shortDated, id: 5, version: 2, rules: { ...shortDated.rules, entry: { ...shortDated.rules.entry, minDelta: 0.18 } } };
    const { posted } = serveRules({ list: [[defaultSet, shortDated], [defaultSet, edited]] });
    const user = userEvent.setup();
    renderRules();

    await user.click(await screen.findByRole("button", { name: "Edit Short dated" }));
    const form = screen.getByRole("form", { name: "Edit Short dated" });
    expect(within(form).getByText(/Saves version 2\. Version 1 stays as it is/)).toBeInTheDocument();
    expect(within(form).getByLabelText("Name")).toHaveValue("Short dated");
    expect(within(form).getByLabelText("Roll when the strike is tested")).not.toBeChecked();
    await fill(user, form, { "Lowest delta": "0.18" });
    await user.click(within(form).getByRole("button", { name: "Save new version" }));

    await waitFor(() =>
      expect(within(screen.getByRole("row", { name: /Short dated/ })).getByText(/^v2/)).toBeInTheDocument(),
    );
    expect(posted).toHaveLength(1);
    expect(posted[0].path).toBe("/api/rules/2/versions");
    expect(posted[0].body).toMatchObject({ name: "Short dated", rules: { entry: { minDelta: 0.18 } } });
  });

  it("should keep the Default rule set's name, which the API will not change", async () => {
    setApiKey(KEY);
    serveRules({ list: [[defaultSet]] });
    const user = userEvent.setup();
    renderRules();

    await user.click(await screen.findByRole("button", { name: "Edit Default" }));
    const form = screen.getByRole("form", { name: "Edit Default" });

    expect(within(form).getByLabelText("Name")).toHaveAttribute("readonly");
    expect(within(form).getByText("The Default rule set keeps its name.")).toBeInTheDocument();
  });

  it("should send a blank rule as null and show the API's refusal on each field it names", async () => {
    setApiKey(KEY);
    const { posted } = serveRules({
      write: () =>
        HttpResponse.json(
          {
            title: "Validation",
            status: 400,
            errors: {
              "rules.entry.minOpenInterest": ["Enter a value."],
              "rules.entry.maxDelta": ["Must be at least the lowest delta (0.2)."],
            },
          },
          { status: 400 },
        ),
    });
    const user = userEvent.setup();
    renderRules();

    await user.click(await screen.findByRole("button", { name: "New rule set" }));
    const form = screen.getByRole("form", { name: "New rule set" });
    await fill(user, form, { Name: "Broken", "Least open interest": "", "Highest delta": "0.1" });
    await user.click(within(form).getByRole("button", { name: "Save rule set" }));

    const openInterest = await within(form).findByLabelText("Least open interest");
    await waitFor(() => expect(openInterest).toHaveAttribute("aria-invalid", "true"));
    expect(openInterest).toHaveAccessibleDescription("Enter a value.");
    expect(within(form).getByLabelText("Highest delta")).toHaveAccessibleDescription(
      "Must be at least the lowest delta (0.2).",
    );
    expect(posted[0].body).toMatchObject({ rules: { entry: { minOpenInterest: null, maxDelta: 0.1 } } });
    expect(screen.getByRole("form", { name: "New rule set" })).toBeInTheDocument();
  });

  it("should show the API's answer when the key may read rule sets but not change them", async () => {
    setApiKey(KEY);
    serveRules({
      write: () =>
        HttpResponse.json(
          { title: "Forbidden", status: 403, detail: "Forbidden: this key lacks rules:write." },
          { status: 403 },
        ),
    });
    const user = userEvent.setup();
    renderRules();

    await user.click(await screen.findByRole("button", { name: "Edit Short dated" }));
    const form = screen.getByRole("form", { name: "Edit Short dated" });
    await user.click(within(form).getByRole("button", { name: "Save new version" }));

    expect(await within(form).findByRole("alert")).toHaveTextContent("Forbidden: this key lacks rules:write.");
  });

  it("should say so when the rule set was edited meanwhile", async () => {
    setApiKey(KEY);
    serveRules({
      write: () =>
        HttpResponse.json(
          {
            title: "Conflict",
            status: 409,
            detail: "The rule set has been edited since; reload it and change its newest version.",
          },
          { status: 409 },
        ),
    });
    const user = userEvent.setup();
    renderRules();

    await user.click(await screen.findByRole("button", { name: "Edit Short dated" }));
    const form = screen.getByRole("form", { name: "Edit Short dated" });
    await user.click(within(form).getByRole("button", { name: "Save new version" }));

    expect(await within(form).findByRole("alert")).toHaveTextContent(
      "The rule set has been edited since; reload it and change its newest version.",
    );
  });

  it("should archive a rule set only once asked twice, and list it with the archived ones", async () => {
    setApiKey(KEY);
    const archived = { ...shortDated, archivedAt: "2026-12-07T15:00:00Z" };
    const { posted } = serveRules({ list: [[defaultSet, shortDated], [defaultSet, archived]] });
    const user = userEvent.setup();
    renderRules();

    const row = await screen.findByRole("row", { name: /Short dated/ });
    await user.click(within(row).getByRole("button", { name: "Archive" }));
    expect(posted).toEqual([]);
    expect(within(row).getByText(/Nothing is deleted\./)).toBeInTheDocument();
    await user.click(within(row).getByRole("button", { name: "Archive Short dated" }));

    const archivedList = await screen.findByRole("region", { name: "Archived · 1" });
    expect(within(archivedList).getByRole("row", { name: /Short dated/ })).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Rule sets · 1" })).toBeInTheDocument();
    expect(posted).toEqual([{ path: "/api/rules/2/archive", body: undefined }]);
  });

  it("should keep a rule set when archive is asked and then declined", async () => {
    setApiKey(KEY);
    const { posted } = serveRules();
    const user = userEvent.setup();
    renderRules();

    const row = await screen.findByRole("row", { name: /Short dated/ });
    await user.click(within(row).getByRole("button", { name: "Archive" }));
    await user.click(within(row).getByRole("button", { name: "Keep it" }));

    expect(within(row).getByRole("button", { name: "Archive" })).toBeInTheDocument();
    expect(posted).toEqual([]);
  });
});
