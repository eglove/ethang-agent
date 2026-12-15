function numberStep() {
  // Each value is the furthest boundary that can still match the rest of the
  // template. The digit runs follow FINITE_PATTERN in SchemaAST.
  let exponentDigits;
  let signedExponentDigits;
  let exponent;
  let fraction;
  let unsigned;
  let finish;
  return (char, suffix) => {
    let match;
    if (char >= "0" && char <= "9") {
      // Extending a run leaves a longer capture than finishing on this digit.
      exponentDigits = signedExponentDigits = exponentDigits || finish;
      fraction = fraction || exponent || finish;
      match = unsigned = unsigned || exponent || finish;
      exponent = undefined;
    } else {
      const sign = char === "+" || char === "-";
      const decimal = char === "." ? fraction : undefined;
      match = sign ? unsigned : decimal;
      unsigned = decimal;
      exponent = char === "e" || char === "E" ? signedExponentDigits : undefined;
      signedExponentDigits = sign ? exponentDigits : undefined;
      exponentDigits = fraction = undefined;
    }
    finish = suffix;
    return match;
  };
}
/** Builds fresh state for one right-to-left scan. @internal */
export function makeSteps(ast) {
  const steps = [];
  for (let i = ast.encodedParts.length - 1; i >= 0; i--) {
    steps.push((_, next, pos) => next && {
      end: pos,
      next
    });
    const literal = ast.literals[i];
    if (literal !== undefined) {
      const pending = new Array(literal.length);
      steps.push((_, suffix, pos, input) => {
        // Keep the suffix that starts one literal-width after this position.
        pending.push(suffix);
        const match = pending.shift();
        return input.startsWith(literal, pos) ? match : undefined;
      });
    } else if (ast.encodedParts[i]._tag === "Number") {
      steps.push(numberStep());
    } else {
      let longest;
      steps.push((_, suffix) => longest ??= suffix);
    }
  }
  return steps;
}
/** @internal */
export function segment(steps, input) {
  // Read backwards so each step already knows which suffix it can leave.
  // Steps retain only the boundaries needed by the next input position.
  const end = input.length;
  const out = [];
  let start = 0;
  let match;
  for (let pos = end; pos >= start; pos--) {
    match = pos === end ? {
      end
    } : undefined;
    const char = input.charAt(pos);
    for (const step of steps) match = step(char, match, pos, input);
  }
  if (!match) return undefined;
  while (match.next) {
    out.push(input.slice(start, match.end));
    start = match.end;
    match = match.next;
  }
  return out;
}
//# sourceMappingURL=templateLiteral.js.map