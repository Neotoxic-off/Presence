import { INDICATOR_STEPS, SETUP_STEPS, type SetupStep } from "@/lib/setup";
import { cn } from "@/lib/utils";

export const STEP_LABELS: Record<SetupStep, string> = {
  admin: "Admin account",
  welcome: "Welcome",
  link: "Steam account",
  notify: "Notifications",
  preferences: "Preferences",
  done: "Done",
};

/** A check mark that draws itself when it mounts; sized and coloured by the parent. */
export function DrawnCheck({ className }: { className?: string }): React.JSX.Element {
  return (
    <svg aria-hidden viewBox="0 0 24 24" fill="none" className={className}>
      <path
        d="M5 12.5l4.2 4.2L19 7"
        pathLength={1}
        stroke="currentColor"
        strokeWidth={2.6}
        strokeLinecap="round"
        strokeLinejoin="round"
        className="animate-draw"
      />
    </svg>
  );
}

function StepNode({
  step,
  state,
}: {
  step: SetupStep;
  state: "done" | "current" | "next";
}): React.JSX.Element {
  const number = INDICATOR_STEPS.indexOf(step) + 1;
  return (
    <span
      className={cn(
        "grid size-8 shrink-0 place-items-center rounded-full text-[13px] font-bold tabular-nums transition-colors duration-base",
        state === "done" && "bg-foreground text-background",
        state === "current" && "bg-background text-foreground ring-2 ring-foreground",
        state === "next" && "border border-border text-muted-foreground",
      )}
    >
      {state === "done" ? <DrawnCheck className="size-4" /> : number}
    </span>
  );
}

/** The wizard's steps as a numbered track: a check on each one behind, a white ring on the current one. */
export function StepIndicator({ current }: { current: SetupStep }): React.JSX.Element {
  const currentIndex = SETUP_STEPS.indexOf(current);
  const position = Math.min(currentIndex + 1, INDICATOR_STEPS.length);

  return (
    <nav aria-label="Setup progress" className="min-w-0 flex-1">
      <p className="text-[13px] font-semibold text-muted-foreground tabular-nums md:hidden">
        {current === "done" ? "All done" : `Step ${position} of ${INDICATOR_STEPS.length}`}
        <span className="text-foreground"> · {STEP_LABELS[current]}</span>
      </p>
      <ol className="hidden items-center gap-3 md:flex">
        {INDICATOR_STEPS.map((step, index) => {
          const state = index < currentIndex ? "done" : index === currentIndex ? "current" : "next";
          return (
            <li
              key={step}
              aria-current={state === "current" ? "step" : undefined}
              className={cn("flex items-center gap-3", index > 0 ? "flex-1" : "shrink-0")}
            >
              {index > 0 && (
                // The track into this step fills once it is reached.
                <span
                  aria-hidden
                  className="h-0.5 min-w-6 flex-1 overflow-hidden rounded-full bg-border"
                >
                  <span
                    className={cn(
                      "block h-full origin-left bg-foreground transition-transform duration-slow ease-out-expo",
                      index <= currentIndex ? "scale-x-100" : "scale-x-0",
                    )}
                  />
                </span>
              )}
              <StepNode step={step} state={state} />
              <span
                className={cn(
                  "text-sm font-semibold whitespace-nowrap",
                  state === "next" ? "text-muted-foreground" : "text-foreground",
                )}
              >
                {STEP_LABELS[step]}
                {state === "done" && <span className="sr-only"> (done)</span>}
              </span>
            </li>
          );
        })}
      </ol>
    </nav>
  );
}
