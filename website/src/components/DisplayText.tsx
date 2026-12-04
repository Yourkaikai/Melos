import '../styles/display-type.css';

/** Give full-width Chinese punctuation a quieter size in display headings. */
export function DisplayText({ children }: { children: string }) {
  return children.split(/([，。])/u).map((part, index) =>
    part === '，' || part === '。'
      ? <span className="display-line__punctuation" key={index}>{part}</span>
      : part,
  );
}
