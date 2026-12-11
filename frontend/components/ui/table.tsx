import * as React from "react";

import { cn } from "@/lib/utils";

/** Dense bordered table; the caller wraps it in its own scroll region. */
const Table = React.forwardRef<HTMLTableElement, React.HTMLAttributes<HTMLTableElement>>(
  ({ className, ...props }, ref) => (
    <table
      ref={ref}
      className={cn(
        "w-full border-separate border-spacing-0 overflow-clip rounded-lg border border-border text-sm",
        className,
      )}
      {...props}
    />
  ),
);
Table.displayName = "Table";

const TableHeader = React.forwardRef<
  HTMLTableSectionElement,
  React.HTMLAttributes<HTMLTableSectionElement>
>(({ className, ...props }, ref) => <thead ref={ref} className={className} {...props} />);
TableHeader.displayName = "TableHeader";

const TableBody = React.forwardRef<
  HTMLTableSectionElement,
  React.HTMLAttributes<HTMLTableSectionElement>
>(({ className, ...props }, ref) => (
  <tbody ref={ref} className={cn("[&_tr:last-child>*]:border-b-0", className)} {...props} />
));
TableBody.displayName = "TableBody";

const TableRow = React.forwardRef<HTMLTableRowElement, React.HTMLAttributes<HTMLTableRowElement>>(
  ({ className, ...props }, ref) => (
    <tr ref={ref} className={cn("group/row", className)} {...props} />
  ),
);
TableRow.displayName = "TableRow";

const TableHead = React.forwardRef<
  HTMLTableCellElement,
  React.ThHTMLAttributes<HTMLTableCellElement>
>(({ className, ...props }, ref) => (
  <th
    ref={ref}
    className={cn(
      "border-b border-border bg-popover px-3 py-2 text-left align-middle text-[13px] font-normal text-muted-foreground",
      className,
    )}
    {...props}
  />
));
TableHead.displayName = "TableHead";

/** Body cell classes, shared by `<td>` and the row-header `<th>`. */
const BODY_CELL =
  "border-b border-divider bg-card px-3 py-[9px] text-left align-middle font-normal transition-colors group-hover/row:bg-row-hover";

const TableCell = React.forwardRef<
  HTMLTableCellElement,
  React.TdHTMLAttributes<HTMLTableCellElement>
>(({ className, ...props }, ref) => (
  <td ref={ref} className={cn(BODY_CELL, className)} {...props} />
));
TableCell.displayName = "TableCell";

const TableRowHeader = React.forwardRef<
  HTMLTableCellElement,
  React.ThHTMLAttributes<HTMLTableCellElement>
>(({ className, ...props }, ref) => (
  <th ref={ref} scope="row" className={cn(BODY_CELL, className)} {...props} />
));
TableRowHeader.displayName = "TableRowHeader";

export { Table, TableHeader, TableBody, TableRow, TableHead, TableCell, TableRowHeader };
