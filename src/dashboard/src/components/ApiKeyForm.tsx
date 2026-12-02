import { Form } from "react-router";

// Asks for the API key the dashboard's calls present (D-15). The key is kept in this tab's memory only: a reload
// asks again, and it is never stored, logged or put in a URL.

export function ApiKeyForm({ message }: { message?: string }) {
  return (
    <Form method="post" className="api-key" aria-label="Enter your API key">
      <input type="hidden" name="intent" value="api-key" />
      <p>
        <label htmlFor="api-key">API key</label>
        <input id="api-key" name="apiKey" type="password" autoComplete="off" required />
      </p>
      {message && <p role="alert">{message}</p>}
      <p className="note">Kept in this tab only; a reload asks for it again.</p>
      <button type="submit">Use key</button>
    </Form>
  );
}
