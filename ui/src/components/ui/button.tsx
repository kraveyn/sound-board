// shadcn/ui Button, restyled: amber primary with dark text, quiet glass secondary and ghost.
import { Slot } from "@radix-ui/react-slot";
import { cva, type VariantProps } from "class-variance-authority";
import * as React from "react";
import { cn } from "@/lib/utils";

const buttonVariants = cva(
  "inline-flex items-center justify-center gap-1.5 whitespace-nowrap font-semibold transition-[background-color,color,box-shadow,transform] duration-150 active:translate-y-px focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring disabled:pointer-events-none disabled:opacity-45 [&_svg]:pointer-events-none [&_svg]:size-3.5 [&_svg]:shrink-0",
  {
    variants: {
      variant: {
        default:
          "bg-primary text-primary-foreground shadow-[0_6px_18px_-6px_rgb(var(--signal)/0.7),inset_0_1px_0_rgb(255_255_255/0.35)] hover:bg-[rgb(255_196_106)]",
        secondary:
          "bg-ink/[0.08] text-ink shadow-[inset_0_0_0_1px_rgb(var(--ink)/0.1),inset_0_1px_0_rgb(255_255_255/0.05)] hover:bg-ink/[0.13]",
        ghost: "text-ink/70 hover:bg-ink/[0.08] hover:text-ink",
        link: "text-signal underline-offset-4 hover:underline",
      },
      size: {
        default: "h-9 rounded-[9px] px-3.5 text-[13px]",
        sm: "h-7 rounded-[7px] px-2.5 text-[12px]",
        lg: "h-10 rounded-[10px] px-4 text-[13.5px]",
        icon: "h-7 w-7 rounded-[7px]",
      },
    },
    defaultVariants: {
      variant: "default",
      size: "default",
    },
  },
);

export interface ButtonProps extends React.ButtonHTMLAttributes<HTMLButtonElement>, VariantProps<typeof buttonVariants> {
  asChild?: boolean;
}

const Button = React.forwardRef<HTMLButtonElement, ButtonProps>(({ className, variant, size, asChild = false, ...props }, ref) => {
  const Comp = asChild ? Slot : "button";
  return <Comp className={cn(buttonVariants({ variant, size, className }))} ref={ref} {...props} />;
});
Button.displayName = "Button";

// eslint-disable-next-line react-refresh/only-export-components
export { Button, buttonVariants };
