import type { NextConfig } from "next";

const nextConfig: NextConfig = {
  output: "standalone",
  // Every page and API answer: no other site may frame Presence (clickjacking),
  // and no browser may guess a type the server did not send.
  headers() {
    return Promise.resolve([
      {
        source: "/:path*",
        headers: [
          { key: "Content-Security-Policy", value: "frame-ancestors 'none'" },
          { key: "X-Frame-Options", value: "DENY" },
          { key: "X-Content-Type-Options", value: "nosniff" },
        ],
      },
    ]);
  },
};

export default nextConfig;
