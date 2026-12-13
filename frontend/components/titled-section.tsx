import { useId } from "react";

/** One block of an account group: a shelf heading over its card. */
export function TitledSection({
  title,
  children,
}: {
  title: string;
  children: React.ReactNode;
}): React.JSX.Element {
  const id = useId();

  return (
    <section aria-labelledby={id} className="flex flex-col gap-2.5">
      <h3 id={id} className="shelf-title">
        {title}
      </h3>
      {children}
    </section>
  );
}
