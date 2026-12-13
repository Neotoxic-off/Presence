import type { Metadata, Viewport } from "next";
import { Geist_Mono, Outfit } from "next/font/google";
import { SessionGate } from "@/components/session-gate";
import { Toaster } from "@/components/ui/toaster";
import "./globals.css";

const outfit = Outfit({ subsets: ["latin"], variable: "--font-outfit" });
const geistMono = Geist_Mono({ subsets: ["latin"], variable: "--font-geist-mono" });

export const metadata: Metadata = {
  title: "Presence",
  description: "Steam in-game presence manager",
};

/** Dark browser chrome and native controls on every surface. */
export const viewport: Viewport = {
  themeColor: "#08070b",
  colorScheme: "dark",
};

export default function RootLayout({
  children,
}: Readonly<{
  children: React.ReactNode;
}>): React.JSX.Element {
  return (
    <html lang="en" className={`${outfit.variable} ${geistMono.variable}`}>
      <body className="antialiased">
        <SessionGate>{children}</SessionGate>
        <Toaster />
      </body>
    </html>
  );
}
