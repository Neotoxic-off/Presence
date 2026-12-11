import type { Metadata } from "next";
import "./globals.css";

export const metadata: Metadata = {
  title: "Presence",
  description: "Steam in-game presence manager",
};

export default function RootLayout({
  children,
}: Readonly<{
  children: React.ReactNode;
}>): React.JSX.Element {
  return (
    <html lang="en">
      <body className="antialiased">{children}</body>
    </html>
  );
}
