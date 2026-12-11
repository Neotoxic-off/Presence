import { createServer, type RequestListener } from "node:http";

export interface LocalServer {
  readonly url: string;
  readonly close: () => Promise<void>;
}

/** A real HTTP server on a free loopback port, for tests that need the network. */
export async function startServer(listener: RequestListener): Promise<LocalServer> {
  const server = createServer(listener);
  await new Promise<void>((resolve) => {
    server.listen(0, "127.0.0.1", resolve);
  });
  const address = server.address();
  if (address === null || typeof address === "string") {
    throw new Error("The local test server did not bind a TCP port");
  }
  return {
    url: `http://127.0.0.1:${address.port}`,
    close: (): Promise<void> =>
      new Promise((resolve, reject) => {
        server.closeAllConnections();
        server.close((error) => {
          if (error) {
            reject(error);
            return;
          }
          resolve();
        });
      }),
  };
}
