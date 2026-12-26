# KBD-01 · Correct text typed with the wrong keyboard layout

**Agreed scope.** Build a reusable C# library and a thin Windows console application for bidirectional Russian ↔ English conversion of the last word. The library owns conversion, and the CLI handles input and output. An independent checker can exercise the executable directly.

The owner approved the Step 3 [C#](KBD-01-CSharp.md) and [Python](KBD-01-Python.md) runs through the local factory on 26 December 2026. Further live runs, remote publication and the course submission need separate approval.

This is a small, controlled first product. The library keeps the conversion rule reusable for the later desktop app. A plain-text CLI lets a checker compare exact results without shell argument escaping, global keyboard hooks or access to a user's typed text.

## Agreed CLI contract

Each invocation reads UTF-8 text from standard input until EOF. Treat the entire stream as one input, even when it contains multiple lines. Apply the last-word rule once. Write only the resulting UTF-8 text to standard output, preserving the original line endings and trailing whitespace. Add no prompts, byte order mark or extra newline. Empty input produces zero output bytes.

The independent checker sends the input bytes, closes standard input to signal EOF and compares the complete standard output with the expected UTF-8 bytes. The JSON string notation in the boundary examples only makes whitespace visible. The executable receives plain text.

## Agreed conversion rules

The last word is the final uninterrupted sequence of non-whitespace characters, including punctuation. Locate it by skipping trailing whitespace. Convert only that word.

- Preserve the entire prefix and all trailing whitespace exactly, including spaces, tabs and line breaks.
- Swap each mapped letter independently. English letters map to the Russian layout and Russian letters map to the English layout, even within the same word. Use only the original input to determine each mapping.
- Preserve unmapped characters within the word. If nothing in the last word maps, leave the input unchanged. Never search earlier words for a match.
- Return empty and whitespace-only input unchanged.

Use standard Windows US English QWERTY and Russian ЙЦУКЕН in both directions. Within the last word, for each mapped source character, return the character produced by the same physical key and Shift state on the target layout. Include punctuation and shifted symbols. Use synthetic text for tests.

| Typed under | Intended layout | Input | Expected output |
| --- | --- | --- | --- |
| English | Russian | `ghbdtn` | `привет` |
| English | Russian | `Ghbdtn` | `Привет` |
| English | Russian | `Hello Ghbdtn` | `Hello Привет` |
| Russian | English | `Привет Руддщ` | `Привет Hello` |
| English | Russian | `,fyfy` | `банан` |
| English | Russian | `Ghbdtn/` | `Привет.` |
| English | Russian | `#` | `№` |
| Russian | English | `№` | `#` |
| Russian | English | `Руддщ` | `Hello` |

Leave global hotkeys, selection replacement and changes to the active Windows layout for later.

## Boundary examples

These examples use JSON strings so whitespace is visible. Compare the entire result without trimming it.

| Input | Expected output | What it checks |
| --- | --- | --- |
| `"Ghbdtn\r\nHello Ghbdtn\t\n"` | `"Ghbdtn\r\nHello Привет\t\n"` | Convert only the last word of the entire stream. Preserve both line endings. |
| `"Ghbdtn"` | `"Привет"` | Add no final newline. |
| `"Hello\tGhbdtn/  \r\n"` | `"Hello\tПривет.  \r\n"` | Preserve the prefix, tab, spaces and Windows line ending. |
| `"Ghbdtn мир"` | `"Ghbdtn vbh"` | Convert the Russian word even though the preceding word uses Latin letters. |
| `"Ghbdtn vbh"` | `"Ghbdtn мир"` | Reverse the conversion while preserving the prefix. |
| `"Gривет"` | `"Пhbdtn"` | Swap a Latin G and five Cyrillic letters independently. |
| `"Пhbdtn"` | `"Gривет"` | A second pass restores this mixed-script example. |
| `"Ghbdtn 😊"` | `"Ghbdtn 😊"` | An unmapped final word must never cause a search backwards. |
| `"Gh😊bdtn"` | `"Пр😊ивет"` | Preserve an unmapped character inside the word. |
| `" \t\r\n"` | `" \t\r\n"` | Preserve whitespace-only input. |
| `""` | `""` | Preserve empty input. |

## Agreed punctuation rule

For each punctuation mark with two possible mappings, infer its source layout from the nearest English or Russian letter in the original last word. On a tie, use the preceding letter. If there is no such letter in that word, preserve the ambiguous mark. A symbol with only one mapping, such as `#`, still converts on its own.

| Input | Expected output | Reason |
| --- | --- | --- |
| `,fyfy` | `банан` | The following `f` selects the English comma key. |
| `Привет.` | `Ghbdtn/` | The preceding `т` selects the Russian period key. |
| `a.ф` | `фюa` | The letters are equally close. Latin `a` selects the English period key. |
| `ф.a` | `a/ф` | The same tie in reverse uses Russian `ф`. |
| `a..ф` | `фю/a` | Each period uses its own nearest letter. |
| `Hello ...` | `Hello ...` | The last word has no letters. Earlier words give no hint. |

Two conversions need not restore the original input. For example, `ю` becomes `.`, then the standalone period remains `.`. Check exact expected outputs in each direction.

## Agreed control defect · whole-line conversion

Use `Ghbdtn` → `Привет` as a public smoke test. Give an independent checker its own expected strings. Compare the exact output from two candidates using the same requirement and checker version.

- The defective candidate converts the whole line. It passes the single-word test but turns `Hello Ghbdtn` into `Руддщ Привет`. The checker must reject it for modifying the prefix.
- The corrected version must return `Hello Привет` and pass all agreed checks in both directions. Keep capitalization as a separate regression test.
- If the checker cannot run or the report belongs to a different candidate, record insufficient evidence. Neither case demonstrates a conversion defect.

These are public examples. Keep any future private cases outside the repository and the coding agent's context.

## Evidence for the course

The [C#](KBD-01-CSharp.md) and [Python](KBD-01-Python.md) task cards record the scope and limits of both live runs. Step 3 uses the project's own commands. The [course task card](../task-template.md) and proof of rejection of the control defect remain separate work.
