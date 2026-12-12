// shadcn/ui Switch, restyled for the smoked-glass widget: smaller, amber when on.
import * as SwitchPrimitives from "@radix-ui/react-switch";
import * as React from "react";
import { cn } from "@/lib/utils";

const Switch = React.forwardRef<
  React.ElementRef<typeof SwitchPrimitives.Root>,
  React.ComponentPropsWithoutRef<typeof SwitchPrimitives.Root>
>(({ className, ...props }, ref) => (
  <SwitchPrimitives.Root
    className={cn(
      "peer inline-flex h-[18px] w-8 shrink-0 items-center rounded-full p-[2px] transition-colors",
      "focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-0",
      "disabled:cursor-not-allowed disabled:opacity-50",
      "data-[state=checked]:bg-primary data-[state=checked]:shadow-[0_0_14px_rgb(var(--signal)/0.45)]",
      "data-[state=unchecked]:bg-ink/15 data-[state=unchecked]:shadow-[inset_0_0_0_1px_rgb(var(--ink)/0.12)]",
      className,
    )}
    {...props}
    ref={ref}
  >
    <SwitchPrimitives.Thumb
      className={cn(
        "pointer-events-none block h-[14px] w-[14px] rounded-full shadow-sm ring-0 transition-transform duration-200",
        "data-[state=checked]:translate-x-[14px] data-[state=checked]:bg-[rgb(var(--on-signal))]",
        "data-[state=unchecked]:translate-x-0 data-[state=unchecked]:bg-ink/75",
      )}
    />
  </SwitchPrimitives.Root>
));
Switch.displayName = SwitchPrimitives.Root.displayName;

export { Switch };
