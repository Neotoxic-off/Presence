import { subscribe } from "node:diagnostics_channel";
import { IncomingMessage } from "node:http";
import { BlockList, isIP } from "node:net";

/** Addresses and CIDR subnets, comma-separated; anything else in the list is skipped. */
export function trustedProxies(setting: string | undefined): BlockList {
  const list = new BlockList();
  for (const entry of (setting ?? "").split(",")) {
    const [address = "", prefix] = entry.trim().split("/");
    const version = isIP(address);
    const family = version === 6 ? "ipv6" : "ipv4";
    const bits = Number(prefix);
    if (version === 0) {
      continue;
    }
    if (prefix === undefined) {
      list.addAddress(address, family);
    } else if (Number.isInteger(bits) && bits >= 0 && bits <= (version === 6 ? 128 : 32)) {
      list.addSubnet(address, bits, family);
    }
  }
  return list;
}

/** An IPv4 address as Node reports it on a dual-stack socket, back to its plain form. */
function plain(address: string): string {
  const mapped = address.startsWith("::ffff:") ? address.slice("::ffff:".length) : "";
  return isIP(mapped) === 4 ? mapped : address;
}

function isTrusted(proxies: BlockList, address: string): boolean {
  const version = isIP(address);
  return version !== 0 && proxies.check(address, version === 6 ? "ipv6" : "ipv4");
}

/**
 * The connection's peer, unless it is a trusted proxy: then the rightmost
 * X-Forwarded-For entry that is not one. Entries left of it were written by
 * the client itself, so they are never believed.
 */
export function clientAddress(
  peer: string | undefined,
  forwardedFor: string | undefined,
  proxies: BlockList,
): string {
  let client = plain(peer ?? "");
  const hops = (forwardedFor ?? "").split(",").map((hop) => plain(hop.trim()));
  for (let index = hops.length - 1; index >= 0 && isTrusted(proxies, client); index--) {
    const hop = hops[index] ?? "";
    if (isIP(hop) === 0) {
      break;
    }
    client = hop;
  }
  return client;
}

const TRUSTED_PROXIES = trustedProxies(process.env["TRUSTED_PROXIES"]);

/**
 * Loaded with `node --import` before the Next server. Next only fills
 * X-Forwarded-For when the client left it out, so a client could pick the
 * address the sign-in throttle counts against. Node publishes every request on
 * this channel before the server's request handler runs: replace the header
 * there with the client address, read past the proxies in TRUSTED_PROXIES only.
 */
export function useSocketAddress(request: IncomingMessage): void {
  request.headers["x-forwarded-for"] = clientAddress(
    request.socket.remoteAddress,
    // Node joins repeated X-Forwarded-For headers; an array only comes from other code.
    String(request.headers["x-forwarded-for"] ?? ""),
    TRUSTED_PROXIES,
  );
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
