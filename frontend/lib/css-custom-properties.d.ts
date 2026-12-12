import "react";

declare module "react" {
  interface CSSProperties {
    /** Position in a staggered entrance, read by the animate-rise utility (app/motion.css). */
    "--i"?: number;
  }
}
