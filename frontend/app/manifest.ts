import type { MetadataRoute } from "next";

/** Installable app: the home screen is how iOS allows push at all. */
export default function manifest(): MetadataRoute.Manifest {
  return {
    name: "Presence",
    short_name: "Presence",
    description: "Steam in-game presence manager",
    start_url: "/",
    display: "standalone",
    background_color: "#08070b",
    theme_color: "#08070b",
    icons: [
      { src: "/icon-192.png", sizes: "192x192", type: "image/png" },
      { src: "/icon-512.png", sizes: "512x512", type: "image/png" },
      { src: "/icon-maskable.png", sizes: "512x512", type: "image/png", purpose: "maskable" },
    ],
  };
}
