import { code, join } from "../codegen.js";
import { tokenize } from "./codeTokens.js";
/** Parse schema expressions and types, keeping their spelling except for tracked references. */
export function parse(source, references, kind) {
  const replacements = [];
  let index = 0;
  const fail = (position = tokens[index]?.start ?? source.length) => {
    throw new Error(`Unsupported ${kind} syntax at offset ${position}: ${source}`);
  };
  const tokens = tokenize(source);
  for (const token of tokens) {
    if (token.kind === "identifier" && token.text.includes("\\")) fail(token.start);
  }
  const isLiteral = token => token?.kind === "string" || token?.kind === "number";
  const at = text => tokens[index]?.text === text;
  const take = text => at(text) ? (index++, true) : false;
  const expect = text => {
    if (!take(text)) fail();
  };
  const identifier = () => {
    const token = tokens[index];
    if (token?.kind !== "identifier") return fail();
    index++;
    return token;
  };
  const reference = (token, shorthand = false) => {
    const fragment = references.get(token.text);
    if (fragment !== undefined) {
      replacements.push({
        token,
        fragment: shorthand ? code`${token.text}: ${fragment}` : fragment
      });
    }
  };
  const list = (end, item) => {
    if (take(end)) return;
    do {
      item();
      if (!take(",")) break;
    } while (!at(end));
    expect(end);
  };
  const path = () => {
    reference(identifier());
    while (take(".")) identifier();
  };
  const type = () => {
    typeMember();
    while (take("|") || take("&")) typeMember();
  };
  const typeMember = () => {
    if (take("readonly") || take("typeof")) {
      typeMember();
      return;
    }
    if (take("(")) {
      type();
      expect(")");
    } else if (take("[")) {
      list("]", () => {
        take("...");
        type();
        take("?");
      });
    } else if (take("{")) {
      while (!take("}")) {
        take("readonly");
        if (take("[")) {
          if (tokens[index]?.kind === "identifier" && tokens[index + 1]?.text === ":") {
            identifier();
            expect(":");
            type();
          } else {
            expression();
          }
          expect("]");
        } else if (tokens[index]?.kind === "identifier" || isLiteral(tokens[index])) {
          index++;
        } else {
          fail();
        }
        take("?");
        expect(":");
        type();
        if (!take(",") && !take(";") && !at("}")) fail();
      }
    } else if (take("-")) {
      if (!isLiteral(tokens[index++])) fail();
    } else if (isLiteral(tokens[index])) {
      index++;
    } else {
      path();
      if (take("<")) list(">", type);
    }
    while (take("[")) expect("]");
  };
  const expression = () => {
    if (take("-") || take("+") || take("!")) {
      expression();
      return;
    }
    if (take("new")) {
      path();
      expect("(");
      list(")", expression);
    } else if (take("(")) {
      if (take(")")) {
        if (take(":")) type();
        expect("=>");
        expression();
        return;
      }
      expression();
      expect(")");
    } else if (take("[")) {
      list("]", () => {
        take("...");
        expression();
      });
    } else if (take("{")) {
      list("}", () => {
        if (take("...")) {
          expression();
          return;
        }
        if (take("[")) {
          expression();
          expect("]");
          expect(":");
          expression();
          return;
        }
        const key = tokens[index++];
        if (key === undefined || key.kind !== "identifier" && !isLiteral(key)) fail();
        if (take(":")) expression();else if (key.kind === "identifier") reference(key, true);else fail();
      });
    } else if (isLiteral(tokens[index])) {
      index++;
    } else {
      if (["function", "class", "await", "yield", "import", "const", "let", "return"].includes(tokens[index]?.text)) {
        fail();
      }
      reference(identifier());
    }
    while (true) {
      if (take(".")) {
        identifier();
      } else if (take("[")) {
        expression();
        expect("]");
      } else if (take("(")) {
        list(")", () => {
          take("...");
          expression();
        });
      } else if (take("<")) {
        list(">", type);
        expect("(");
        list(")", expression);
      } else {
        break;
      }
    }
  };
  if (kind === "Type") type();else expression();
  if (index !== tokens.length) fail();
  const parts = [];
  let end = 0;
  for (const {
    token,
    fragment
  } of replacements) {
    parts.push(source.slice(end, token.start), fragment);
    end = token.end;
  }
  parts.push(source.slice(end));
  return join(parts, "");
}
//# sourceMappingURL=codeExpression.js.map