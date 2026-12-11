import { subscribe } from "node:diagnostics_channel";
import { IncomingMessage } from "node:http";

/**
 * Loaded with `node --import` before the Next server. No proxy stands in front of
 * the container, and Next only fills X-Forwarded-For when the client left it out,
 * so a client could pick the address the login lockout counts against. Node
 * publishes every request on this channel before the server's request handler
 * runs: replace the header there with the connection's peer address.
 */
export function useSocketAddress(request: IncomingMessage): void {
  request.headers["x-forwarded-for"] = request.socket.remoteAddress ?? "";
}

function requestOf(message: unknown): IncomingMessage | null {
  if (typeof message !== "object" || message === null || !("request" in message)) {
    return null;
  }
  return message.request instanceof IncomingMessage ? message.request : null;
}

subscribe("http.server.request.start", (message) => {
  const request = requestOf(message);
  if (request !== null) {
    useSocketAddress(request);
  }
});
