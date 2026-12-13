// Opening quote marks hang outside the text, so a line that starts with one still lines up with the lines
// around it. Song and video titles often start with one.
const OPENING = /^["“‘'«„‚]/;

export function opensWithQuote(text: unknown): text is string {
  return typeof text === "string" && OPENING.test(text);
}

/** The text, with a leading quote mark pulled out into the margin. Give the parent `has-hang` if it clips. */
export function Hang({ text }: { text: string }) {
  if (!OPENING.test(text)) return <>{text}</>;
  return (
    <>
      <span className="hang-quote">{text[0]}</span>
      {text.slice(1)}
    </>
  );
}
