import { useCallback, useState } from "react";
import { useLoaderData } from "react-router";

import type { Cycle, CycleLeg } from "../api/positions.ts";
import { ApiKeyForm } from "../components/ApiKeyForm.tsx";
import { ClosedCycles } from "../components/ClosedCycles.tsx";
import { CycleCard } from "../components/CycleCard.tsx";
import { LegForm } from "../components/LegForm.tsx";
import { VoidCycles } from "../components/VoidCycles.tsx";
import { marketTime } from "../format.ts";
import "./Positions.css";
import type { LoaderData } from "./positionsData.ts";

// The Positions tab (UC-2): the open cycles with their figures, price strip and cutoffs, the form that records a
// leg, the closed cycles with their realized return, and the cycles marked void.

/** Shown while the tab's first load runs. */
export function PositionsLoading() {
  return <p>Loading positions…</p>;
}

type FormState = { mode: "closed" } | { mode: "record" } | { mode: "edit"; cycle: Cycle; leg: CycleLeg };

export function Positions() {
  const data = useLoaderData<LoaderData>();
  const [form, setForm] = useState<FormState>({ mode: "closed" });
  const closeForm = useCallback(() => setForm({ mode: "closed" }), []);
  const editLegOf = useCallback((cycle: Cycle, leg: CycleLeg) => setForm({ mode: "edit", cycle, leg }), []);

  if (data.kind === "needs-key") {
    return (
      <main className="positions">
        <h1>Positions</h1>
        <ApiKeyForm message={data.message} />
      </main>
    );
  }

  // The newest underlying price across the open cycles, for the line above them.
  const freshest =
    data.open
      .map((c) => c.prices.underlying)
      .filter((p) => p !== null)
      .reduce<(typeof data.open)[number]["prices"]["underlying"]>(
        (newest, p) => (newest === null || Date.parse(p.asOf) > Date.parse(newest.asOf) ? p : newest),
        null,
      );

  return (
    <main className="positions">
      <h1>Positions</h1>
      {freshest !== null && (
        <p className="freshness">
          <strong>{freshest.freshness.toUpperCase()}</strong> prices as of {marketTime(freshest.asOf)}
        </p>
      )}

      <section aria-labelledby="open-heading">
        <h2 id="open-heading">Open cycles · {data.open.length}</h2>
        <p className="note">Each cycle is the legs you recorded by hand, with its levels from its rule set.</p>
        {data.open.length === 0 && data.closed.length === 0 && data.voided.length === 0 && (
          <div className="empty">
            <p>
              <strong>No cycles recorded yet</strong>
            </p>
            <p>A cycle opens with the first cash-secured put you record.</p>
          </div>
        )}
        {data.open.map((cycle) => (
          <CycleCard key={cycle.id} cycle={cycle} onEditLeg={editLegOf} />
        ))}
        {data.moreOpen && <p className="note">Showing the newest 50 open cycles.</p>}
      </section>

      <section aria-label="Record">
        {form.mode === "closed" ? (
          <button type="button" onClick={() => setForm({ mode: "record" })}>
            Record a leg
          </button>
        ) : (
          <LegForm
            key={form.mode === "edit" ? `edit-${form.leg.id}` : "record"}
            openCycles={data.open}
            editing={form.mode === "edit" ? { cycle: form.cycle, leg: form.leg } : undefined}
            onDone={closeForm}
          />
        )}
      </section>

      <ClosedCycles cycles={data.closed} />
      {data.moreClosed && <p className="note">Showing the newest 50 closed cycles.</p>}

      <VoidCycles cycles={data.voided} />
      {data.moreVoided && <p className="note">Showing the newest 50 void cycles.</p>}
    </main>
  );
}
