import "react";

declare module "react" {
  interface CSSProperties {
    /** Position in a staggered entrance, read by the animate-rise utility (app/motion.css). */
    "--i"?: number;
    /** Direction a dot of the success burst flies out to, read by animate-burst-dot (app/motion.css). */
    "--angle"?: string;
  }
}
