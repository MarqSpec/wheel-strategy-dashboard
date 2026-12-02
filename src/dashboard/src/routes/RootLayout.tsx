import { NavLink, Outlet, useNavigation } from "react-router";

// The layout every route renders inside: shared chrome and a pending indicator around the matched child route.
export function RootLayout() {
  const navigation = useNavigation();
  return (
    <>
      <nav aria-label="Tabs">
        <NavLink to="/scanner">Scanner</NavLink>
        <NavLink to="/positions">Positions</NavLink>
        <NavLink to="/history">History</NavLink>
        <NavLink to="/backtest">Backtest</NavLink>
      </nav>
      {navigation.state === "loading" && <output>Loading…</output>}
      <Outlet />
    </>
  );
}
