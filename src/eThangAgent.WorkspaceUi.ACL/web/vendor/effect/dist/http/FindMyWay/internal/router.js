/*
 * MIT License
 *
 * Copyright (c) 2017-2019 Tomas Della Vedova
 *
 * Permission is hereby granted, free of charge, to any person obtaining a copy
 * of this software and associated documentation files (the "Software"), to deal
 * in the Software without restriction, including without limitation the rights
 * to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
 * copies of the Software, and to permit persons to whom the Software is
 * furnished to do so, subject to the following conditions:
 *
 * The above copyright notice and this permission notice shall be included in all
 * copies or substantial portions of the Software.
 *
 * THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
 * IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
 * FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
 * AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
 * LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
 * OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
 * SOFTWARE.
 */
import * as QS from "./queryString.js";
const FULL_PATH_REGEXP = /^https?:\/\/.*?\//;
const OPTIONAL_PARAM_REGEXP = /(\/:[^/()]*?)\?(\/?)/;
const emptyParamsArray = [];
// Matches one terminal parameter without wildcard, regex, or static suffix syntax.
const CLEAN_SINGLE_PARAM_REGEXP = /^[^:*(]*\/:[^/:*(.-]+$/;
const isCleanSingleTrailingParam = path => CLEAN_SINGLE_PARAM_REGEXP.test(path);
/**
 * Registers `handler` at `path` unless a route is already declared there. A
 * route declared there later replaces it.
 *
 * @internal
 */
export const onFallback = (router, method, path, handler) => router.on(method === "*" ? httpMethods : method, path, handler, true);
/**
 * @internal
 */
export const make = (options = {}) => new RouterImpl(options);
/** @internal */
export const getMaxParamLengthExceeded = router => {
  const impl = router;
  return impl.maxParamLengthExceeded ? impl.options.maxParamLength : undefined;
};
class RouterImpl {
  constructor(options = {}) {
    this.options = {
      ignoreTrailingSlash: true,
      ignoreDuplicateSlashes: true,
      caseSensitive: false,
      maxParamLength: 100,
      ...options,
      useSemicolonDelimiter: options.useSemicolonDelimiter !== false,
      decodeStaticPath: options.decodeStaticPath !== false
    };
  }
  options;
  maxParamLengthExceeded = false;
  routes = [];
  trees = /*#__PURE__*/Object.create(null);
  staticRoutes = /*#__PURE__*/Object.create(null);
  singleParamRoutes = /*#__PURE__*/Object.create(null);
  singleParamDisabled = /*#__PURE__*/Object.create(null);
  brothersNodesStack = [];
  singleParamArray = [""];
  on(method, path, handler, fallback = false) {
    const optionalParamMatch = path.match(OPTIONAL_PARAM_REGEXP);
    if (optionalParamMatch && optionalParamMatch.index !== undefined) {
      assert(path.length === optionalParamMatch.index + optionalParamMatch[0].length, "Optional Parameter needs to be the last parameter of the path");
      const pathFull = path.replace(OPTIONAL_PARAM_REGEXP, "$1$2");
      const pathOptional = path.replace(OPTIONAL_PARAM_REGEXP, "$2") || "/";
      this.on(method, pathFull, handler, fallback);
      this.on(method, pathOptional, handler, fallback);
      return;
    }
    if (this.options.ignoreDuplicateSlashes) {
      path = removeDuplicateSlashes(path);
    }
    if (this.options.ignoreTrailingSlash) {
      path = trimLastSlash(path);
    }
    const methods = typeof method === "string" ? [method] : method;
    for (const method of methods) {
      this._on(method, path, handler, fallback);
    }
  }
  all(path, handler) {
    this.on(httpMethods, path, handler);
  }
  _on(method, path, handler, fallback) {
    if (this.trees[method] === undefined) {
      this.trees[method] = new StaticNode("/");
    }
    let pattern = path;
    if (pattern === "*" && this.trees[method].prefix.length !== 0) {
      const currentRoot = this.trees[method];
      this.trees[method] = new StaticNode("");
      this.trees[method].staticChildren["/"] = currentRoot;
    }
    let parentNodePathIndex = this.trees[method].prefix.length;
    let currentNode = this.trees[method];
    const params = [];
    for (let i = 0; i <= pattern.length; i++) {
      if (pattern.charCodeAt(i) === 58 && pattern.charCodeAt(i + 1) === 58) {
        // It's a double colon
        i++;
        continue;
      }
      const isParametricNode = pattern.charCodeAt(i) === 58 && pattern.charCodeAt(i + 1) !== 58;
      const isWildcardNode = pattern.charCodeAt(i) === 42;
      if (isParametricNode || isWildcardNode || i === pattern.length && i !== parentNodePathIndex) {
        let staticNodePath = pattern.slice(parentNodePathIndex, i);
        if (!this.options.caseSensitive) {
          staticNodePath = staticNodePath.toLowerCase();
        }
        staticNodePath = this.escapePercent(staticNodePath.split("::").join(":"));
        // add the static part of the route to the tree
        currentNode = currentNode.createStaticChild(staticNodePath);
      }
      if (isParametricNode) {
        let isRegexNode = false;
        let isParamSafe = true;
        let backtrack = "";
        const regexps = [];
        let nodePatternParts = "";
        let lastParamStartIndex = i + 1;
        for (let j = lastParamStartIndex;; j++) {
          const charCode = pattern.charCodeAt(j);
          const isRegexParam = charCode === 40;
          const isStaticPart = charCode === 45 || charCode === 46;
          const isEndOfNode = charCode === 47 || j === pattern.length;
          if (isRegexParam || isStaticPart || isEndOfNode) {
            const paramName = pattern.slice(lastParamStartIndex, j);
            params.push(paramName);
            isRegexNode = isRegexNode || isRegexParam || isStaticPart;
            if (isRegexParam) {
              const endOfRegexIndex = getClosingParenthensePosition(pattern, j);
              const regexString = pattern.slice(j, endOfRegexIndex + 1);
              regexps.push(trimRegExpStartAndEnd(regexString));
              j = endOfRegexIndex + 1;
              isParamSafe = true;
            } else {
              regexps.push(isParamSafe ? "(.*?)" : `(${backtrack}|(?:(?!${backtrack}).)*)`);
              isParamSafe = false;
            }
            const staticPartStartIndex = j;
            for (; j < pattern.length; j++) {
              const charCode = pattern.charCodeAt(j);
              if (charCode === 47) break;
              if (charCode === 58) {
                const nextCharCode = pattern.charCodeAt(j + 1);
                if (nextCharCode === 58) j++;else break;
              }
            }
            let staticPart = pattern.slice(staticPartStartIndex, j);
            if (staticPart) {
              staticPart = this.escapePercent(staticPart.split("::").join(":"));
              regexps.push(backtrack = escapeRegExp(staticPart));
            }
            lastParamStartIndex = j + 1;
            nodePatternParts += "()" + staticPart;
            if (isEndOfNode || pattern.charCodeAt(j) === 47 || j === pattern.length) {
              const nodePattern = isRegexNode ? nodePatternParts : staticPart;
              const nodePath = pattern.slice(i, j);
              pattern = pattern.slice(0, i + 1) + nodePattern + pattern.slice(j);
              i += nodePattern.length;
              const regex = isRegexNode ? new RegExp("^" + regexps.join("") + "$") : undefined;
              currentNode = currentNode.createParametricChild(regex, staticPart, nodePath);
              parentNodePathIndex = i + 1;
              break;
            }
          }
        }
      } else if (isWildcardNode) {
        // add the wildcard parameter
        params.push("*");
        currentNode = currentNode.createWildcardChild();
        parentNodePathIndex = i + 1;
        if (i !== pattern.length - 1) {
          throw new Error("Wildcard must be the last character in the route");
        }
      }
    }
    if (!this.options.caseSensitive) {
      pattern = pattern.toLowerCase();
    }
    if (pattern === "*") {
      pattern = "/*";
    }
    const route = {
      method,
      path,
      pattern,
      params,
      handler,
      fallback
    };
    for (let i = 0; i < this.routes.length; i++) {
      const existRoute = this.routes[i];
      if (existRoute.method !== method || existRoute.pattern !== pattern) continue;
      // Different regex nodes can share a normalized pattern.
      if (currentNode.routes?.includes(existRoute)) {
        if (fallback) return;
        if (existRoute.fallback) {
          this.routes[i] = route;
          currentNode.replaceRoute(route);
          return;
        }
      }
      throw new Error(`Method '${method}' already declared for route '${pattern}'`);
    }
    this.routes.push(route);
    currentNode.addRoute(route);
    // Cache static routes by normalized path for direct lookup.
    if (params.length === 0) {
      const staticKey = this.escapePercent(pattern.split("::").join(":"));
      const store = this.staticRoutes[method] ??= new Map();
      if (!store.has(staticKey)) {
        store.set(staticKey, currentNode.handlerStorage.unconstrainedHandler);
      }
    } else if (isCleanSingleTrailingParam(path)) {
      // Cache "/prefix/:param" routes for direct prefix matching.
      if (this.singleParamDisabled[method] !== true) {
        let prefix = path.slice(0, path.indexOf(":"));
        if (!this.options.caseSensitive) {
          prefix = prefix.toLowerCase();
        }
        prefix = this.escapePercent(prefix);
        const store = this.singleParamRoutes[method] ??= new Map();
        if (!store.has(prefix)) {
          store.set(prefix, currentNode.handlerStorage.unconstrainedHandler);
        }
      }
    } else if (/[(*]|[^/]:|:[^/]*[-.]/.test(path)) {
      // Complex parameters may shadow a cached single-parameter route.
      this.singleParamDisabled[method] = true;
      delete this.singleParamRoutes[method];
    }
  }
  // Decoded lookups see a literal % in the request as %25.
  escapePercent(path) {
    return this.options.decodeStaticPath ? path.split("%").join("%25") : path;
  }
  has(method, path) {
    const node = this.trees[method];
    if (node === undefined) {
      return false;
    }
    const staticNode = node.getStaticChild(path);
    if (staticNode === undefined) {
      return false;
    }
    return staticNode.isLeafNode;
  }
  find(method, path) {
    this.maxParamLengthExceeded = false;
    let currentNode = this.trees[method];
    if (currentNode === undefined) return undefined;
    let querystring = "";
    let decodeParam;
    const useSemicolonDelimiter = this.options.useSemicolonDelimiter;
    // Skip normalization for canonical lowercase paths.
    let clean = path.charCodeAt(0) === 47 && (path.length === 1 || path.charCodeAt(path.length - 1) !== 47);
    if (clean) {
      for (let i = 1; i < path.length; i++) {
        const code = path.charCodeAt(i);
        if (code === 37 || code === 63 || code === 59 && useSemicolonDelimiter || code === 35 || code >= 65 && code <= 90 || code === 47 && path.charCodeAt(i - 1) === 47) {
          clean = false;
          break;
        }
      }
    }
    if (!clean) {
      if (path.charCodeAt(0) !== 47) {
        // 47 is '/'
        path = path.replace(FULL_PATH_REGEXP, "/");
      }
      if (this.options.decodeStaticPath) {
        try {
          const sanitizedUrl = safeDecodeURI(path, useSemicolonDelimiter);
          path = sanitizedUrl.path;
          querystring = sanitizedUrl.querystring;
          if (sanitizedUrl.shouldDecodeParam) {
            decodeParam = safeDecodeURIComponent;
          }
        } catch {
          return undefined;
        }
      } else {
        const end = pathEnd(path, useSemicolonDelimiter);
        querystring = path.slice(end + 1);
        path = path.slice(0, end);
        if (path.includes("%")) {
          decodeParam = tryDecodeURIComponent;
        }
      }
      if (this.options.ignoreDuplicateSlashes) {
        path = removeDuplicateSlashes(path);
      }
      if (this.options.ignoreTrailingSlash) {
        path = trimLastSlash(path);
      }
    }
    const originPath = path;
    if (!clean && this.options.caseSensitive === false) {
      path = path.toLowerCase();
    }
    const maxParamLength = this.options.maxParamLength;
    const staticStore = this.staticRoutes[method];
    if (staticStore !== undefined) {
      const handle = staticStore.get(path);
      if (handle !== undefined) {
        return {
          handler: handle.handler,
          params: handle.createParams(emptyParamsArray),
          searchParams: QS.parse(querystring)
        };
      }
    }
    const singleParamStore = this.singleParamRoutes[method];
    if (singleParamStore !== undefined) {
      const prefixLength = path.lastIndexOf("/") + 1;
      const handle = singleParamStore.get(path.slice(0, prefixLength));
      if (handle !== undefined && path.length > prefixLength) {
        let param = originPath.slice(prefixLength);
        if (decodeParam !== undefined) {
          param = decodeParam(param);
        }
        // A malformed escape falls through to the tree, where another route may match.
        if (param !== undefined) {
          if (param.length <= maxParamLength) {
            this.singleParamArray[0] = param;
            return {
              handler: handle.handler,
              params: handle.createParams(this.singleParamArray),
              searchParams: QS.parse(querystring)
            };
          }
          this.maxParamLengthExceeded = true;
        }
      }
    }
    let pathIndex = currentNode.prefix.length;
    const params = [];
    const pathLen = path.length;
    // Reuse this router's synchronous backtracking stack.
    const brothersNodesStack = this.brothersNodesStack;
    brothersNodesStack.length = 0;
    while (true) {
      if (pathIndex === pathLen && currentNode.isLeafNode) {
        const handle = currentNode.handlerStorage?.find();
        if (handle !== undefined) {
          return {
            handler: handle.handler,
            params: handle.createParams(params),
            searchParams: QS.parse(querystring)
          };
        }
      }
      let node = currentNode.getNextNode(path, pathIndex, brothersNodesStack, params.length);
      while (true) {
        // No child matched, or its parameter did not: resume from the next brother node.
        if (node === undefined) {
          if (brothersNodesStack.length === 0) {
            return undefined;
          }
          const brotherNodeState = brothersNodesStack.pop();
          pathIndex = brotherNodeState.brotherPathIndex;
          params.splice(brotherNodeState.paramsCount);
          node = brotherNodeState.brotherNode;
        }
        if (node._tag === "StaticNode") {
          pathIndex += node.prefix.length;
          break;
        }
        const isWildcard = node._tag === "WildcardNode";
        let paramEndIndex = isWildcard ? pathLen : originPath.indexOf("/", pathIndex);
        if (paramEndIndex === -1) {
          paramEndIndex = pathLen;
        }
        let param = originPath.slice(pathIndex, paramEndIndex);
        if (decodeParam !== undefined) {
          param = decodeParam(param);
        }
        if (param !== undefined && this.pushParam(node, param, params)) {
          pathIndex = paramEndIndex;
          break;
        }
        node = undefined;
      }
      currentNode = node;
    }
  }
  pushParam(node, param, params) {
    if (node._tag === "WildcardNode") {
      params.push(param);
      return true;
    }
    const maxParamLength = this.options.maxParamLength;
    if (node.regex === undefined) {
      if (param.length > maxParamLength) {
        this.maxParamLengthExceeded = true;
        return false;
      }
      params.push(param);
      return true;
    }
    const matchedParameters = node.regex.exec(param);
    if (matchedParameters === null) {
      return false;
    }
    for (let i = 1; i < matchedParameters.length; i++) {
      if ((matchedParameters[i] ?? "").length > maxParamLength) {
        this.maxParamLengthExceeded = true;
        return false;
      }
    }
    for (let i = 1; i < matchedParameters.length; i++) {
      params.push(matchedParameters[i] ?? "");
    }
    return true;
  }
}
class HandlerStorage {
  handlers = [];
  unconstrainedHandler;
  find() {
    return this.unconstrainedHandler;
  }
  add(route) {
    const handler = {
      params: route.params,
      handler: route.handler,
      createParams: makeCreateParams(route.params)
    };
    this.handlers.push(handler);
    this.unconstrainedHandler = this.handlers[0];
  }
  // The lookup caches hold this handler by reference, so update it in place.
  replace(route) {
    const handler = this.unconstrainedHandler;
    handler.params = route.params;
    handler.handler = route.handler;
    handler.createParams = makeCreateParams(route.params);
  }
}
class NodeBase {
  isLeafNode = false;
  routes;
  handlerStorage;
  addRoute(route) {
    if (this.routes === undefined) {
      this.routes = [route];
    } else {
      this.routes.push(route);
    }
    if (this.handlerStorage === undefined) {
      this.handlerStorage = new HandlerStorage();
    }
    this.isLeafNode = true;
    this.handlerStorage.add(route);
  }
  replaceRoute(route) {
    this.routes = [route];
    this.handlerStorage.replace(route);
  }
}
class ParentNode extends NodeBase {
  staticChildren = /*#__PURE__*/Object.create(null);
  findStaticMatchingChild(path, pathIndex) {
    const staticChild = this.staticChildren[path.charAt(pathIndex)];
    if (staticChild === undefined || !staticChild.matchPrefix(path, pathIndex)) {
      return undefined;
    }
    return staticChild;
  }
  getStaticChild(path, pathIndex = 0) {
    if (path.length === pathIndex) {
      return this;
    }
    const staticChild = this.findStaticMatchingChild(path, pathIndex);
    if (staticChild === undefined) {
      return undefined;
    }
    return staticChild.getStaticChild(path, pathIndex + staticChild.prefix.length);
  }
  createStaticChild(path) {
    if (path.length === 0) {
      return this;
    }
    let staticChild = this.staticChildren[path.charAt(0)];
    if (staticChild) {
      let i = 1;
      for (; i < staticChild.prefix.length; i++) {
        if (path.charCodeAt(i) !== staticChild.prefix.charCodeAt(i)) {
          staticChild = staticChild.split(this, i);
          break;
        }
      }
      return staticChild.createStaticChild(path.slice(i));
    }
    const label = path.charAt(0);
    this.staticChildren[label] = new StaticNode(path);
    return this.staticChildren[label];
  }
}
class StaticNode extends ParentNode {
  _tag = "StaticNode";
  constructor(prefix) {
    super();
    this.setPrefix(prefix);
  }
  prefix;
  matchPrefix;
  parametricChildren = [];
  wildcardChild;
  setPrefix(prefix) {
    this.prefix = prefix;
    // Child selection already matched the first character.
    if (prefix.length === 1) {
      this.matchPrefix = (_path, _pathIndex) => true;
    } else {
      const tail = prefix.slice(1);
      this.matchPrefix = (path, pathIndex) => path.startsWith(tail, pathIndex + 1);
    }
  }
  getParametricChild(regex) {
    if (regex === undefined) {
      return this.parametricChildren.find(child => child.isRegex === false);
    }
    const source = regex.source;
    return this.parametricChildren.find(child => {
      if (child.regex === undefined) {
        return false;
      }
      return child.regex.source === source;
    });
  }
  createParametricChild(regex, staticSuffix, nodePath) {
    let child = this.getParametricChild(regex);
    if (child !== undefined) {
      child.nodePaths.add(nodePath);
      return child;
    }
    child = new ParametricNode(regex, staticSuffix, nodePath);
    this.parametricChildren.push(child);
    this.parametricChildren.sort((child1, child2) => {
      if (!child1.isRegex) return 1;
      if (!child2.isRegex) return -1;
      if (child1.staticSuffix === undefined) return 1;
      if (child2.staticSuffix === undefined) return -1;
      if (child2.staticSuffix.endsWith(child1.staticSuffix)) return 1;
      if (child1.staticSuffix.endsWith(child2.staticSuffix)) return -1;
      return 0;
    });
    return child;
  }
  createWildcardChild() {
    if (this.wildcardChild === undefined) {
      this.wildcardChild = new WildcardNode();
    }
    return this.wildcardChild;
  }
  split(parentNode, length) {
    const parentPrefix = this.prefix.slice(0, length);
    const childPrefix = this.prefix.slice(length);
    this.setPrefix(childPrefix);
    const staticNode = new StaticNode(parentPrefix);
    staticNode.staticChildren[childPrefix.charAt(0)] = this;
    parentNode.staticChildren[parentPrefix.charAt(0)] = staticNode;
    return staticNode;
  }
  getNextNode(path, pathIndex, nodeStack, paramsCount) {
    let node = this.findStaticMatchingChild(path, pathIndex);
    let parametricBrotherNodeIndex = 0;
    if (node === undefined) {
      if (this.parametricChildren.length === 0) {
        return this.wildcardChild;
      }
      node = this.parametricChildren[0];
      parametricBrotherNodeIndex = 1;
    }
    if (this.wildcardChild !== undefined) {
      nodeStack.push({
        paramsCount,
        brotherPathIndex: pathIndex,
        brotherNode: this.wildcardChild
      });
    }
    for (let i = this.parametricChildren.length - 1; i >= parametricBrotherNodeIndex; i--) {
      nodeStack.push({
        paramsCount,
        brotherPathIndex: pathIndex,
        brotherNode: this.parametricChildren[i]
      });
    }
    return node;
  }
}
class ParametricNode extends ParentNode {
  _tag = "ParametricNode";
  regex;
  staticSuffix;
  constructor(regex, staticSuffix, nodePath) {
    super();
    this.regex = regex;
    this.staticSuffix = staticSuffix;
    this.isRegex = !!regex;
    this.nodePaths = new Set([nodePath]);
  }
  isRegex;
  nodePaths;
  getNextNode(path, pathIndex) {
    return this.findStaticMatchingChild(path, pathIndex);
  }
}
class WildcardNode extends NodeBase {
  _tag = "WildcardNode";
  getNextNode(_path, _pathIndex, _nodeStack, _paramsCount) {
    return undefined;
  }
}
const assert = (condition, message) => {
  if (!condition) {
    throw new Error(message);
  }
};
function removeDuplicateSlashes(path) {
  if (path.indexOf("//") === -1) {
    return path;
  }
  return path.replace(/\/\/+/g, "/");
}
function trimLastSlash(path) {
  if (path.length > 1 && path.charCodeAt(path.length - 1) === 47) {
    return path.slice(0, -1);
  }
  return path;
}
function makeCreateParams(params) {
  const len = params.length;
  if (len === 0) {
    return () => Object.create(null);
  }
  return function (paramsArray) {
    const paramsObject = Object.create(null);
    for (let i = 0; i < len; i++) {
      paramsObject[params[i]] = paramsArray[i];
    }
    return paramsObject;
  };
}
/** @internal */
export function getClosingParenthensePosition(path, idx) {
  // `path.indexOf()` will always return the first position of the closing parenthese,
  // but it's inefficient for grouped or wrong regexp expressions.
  // see issues #62 and #63 for more info
  let parentheses = 1;
  while (idx < path.length) {
    idx++;
    // ignore skipped chars
    if (path[idx] === "\\") {
      idx++;
      continue;
    }
    if (path[idx] === ")") {
      parentheses--;
    } else if (path[idx] === "(") {
      parentheses++;
    }
    if (!parentheses) return idx;
  }
  throw new TypeError("Invalid regexp expression in \"" + path + "\"");
}
function trimRegExpStartAndEnd(regexString) {
  // removes chars that marks start "^" and end "$" of regexp
  if (regexString.charCodeAt(1) === 94) {
    regexString = regexString.slice(0, 1) + regexString.slice(2);
  }
  if (regexString.charCodeAt(regexString.length - 2) === 36) {
    regexString = regexString.slice(0, regexString.length - 2) + regexString.slice(regexString.length - 1);
  }
  return regexString;
}
function escapeRegExp(string) {
  return string.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}
// It must spot all the chars where decodeURIComponent(x) !== decodeURI(x)
// The chars are: # $ & + , / : ; = ? @
function decodeComponentChar(highCharCode, lowCharCode) {
  if (highCharCode === 50) {
    if (lowCharCode === 53) return "%";
    if (lowCharCode === 51) return "#";
    if (lowCharCode === 52) return "$";
    if (lowCharCode === 54) return "&";
    if (lowCharCode === 66) return "+";
    if (lowCharCode === 98) return "+";
    if (lowCharCode === 67) return ",";
    if (lowCharCode === 99) return ",";
    if (lowCharCode === 70) return "/";
    if (lowCharCode === 102) return "/";
    return undefined;
  }
  if (highCharCode === 51) {
    if (lowCharCode === 65) return ":";
    if (lowCharCode === 97) return ":";
    if (lowCharCode === 66) return ";";
    if (lowCharCode === 98) return ";";
    if (lowCharCode === 68) return "=";
    if (lowCharCode === 100) return "=";
    if (lowCharCode === 70) return "?";
    if (lowCharCode === 102) return "?";
    return undefined;
  }
  if (highCharCode === 52 && lowCharCode === 48) {
    return "@";
  }
  return undefined;
}
function pathEnd(path, useSemicolonDelimiter) {
  for (let i = 1; i < path.length; i++) {
    const charCode = path.charCodeAt(i);
    if (charCode === 63 || charCode === 35 || charCode === 59 && useSemicolonDelimiter) {
      return i;
    }
  }
  return path.length;
}
function safeDecodeURI(path, useSemicolonDelimiter) {
  let shouldDecode = false;
  let shouldDecodeParam = false;
  let querystring = "";
  let escaped = "";
  let escapedEnd = 0;
  for (let i = 1; i < path.length; i++) {
    const charCode = path.charCodeAt(i);
    if (charCode === 37) {
      const highCharCode = path.charCodeAt(i + 1);
      const lowCharCode = path.charCodeAt(i + 2);
      if (decodeComponentChar(highCharCode, lowCharCode) === undefined) {
        shouldDecode = true;
      } else {
        shouldDecodeParam = true;
        // %25 - encoded % char. We need to encode one more time to prevent double decoding.
        // Append the escaped text instead of rewriting `path`, which copies the whole path
        // for every escape (find-my-way PR #455).
        if (highCharCode === 50 && lowCharCode === 53) {
          shouldDecode = true;
          escaped += path.slice(escapedEnd, i) + "%2525";
          escapedEnd = i + 3;
        }
        i += 2;
      }
      // Some systems do not follow RFC and separate the path and query
      // string with a `;` character (code 59), e.g. `/foo;jsessionid=123456`.
      // Thus, we split on `;` as well as `?` and `#` unless disabled.
    } else if (charCode === 63 || charCode === 59 && useSemicolonDelimiter || charCode === 35) {
      querystring = path.slice(i + 1);
      path = path.slice(0, i);
      break;
    }
  }
  if (escapedEnd > 0) {
    path = escaped + path.slice(escapedEnd);
  }
  const decodedPath = shouldDecode ? decodeURI(path) : path;
  return {
    path: decodedPath,
    querystring,
    shouldDecodeParam
  };
}
function tryDecodeURIComponent(uriComponent) {
  try {
    return decodeURIComponent(uriComponent);
  } catch {
    return undefined;
  }
}
// Second decoding pass: expects safeDecodeURI to have decoded every other escape.
function safeDecodeURIComponent(uriComponent) {
  const startIndex = uriComponent.indexOf("%");
  if (startIndex === -1) return uriComponent;
  let decoded = "";
  let lastIndex = startIndex;
  for (let i = startIndex; i < uriComponent.length; i++) {
    if (uriComponent.charCodeAt(i) === 37) {
      if (i + 2 >= uriComponent.length) break;
      const highCharCode = uriComponent.charCodeAt(i + 1);
      const lowCharCode = uriComponent.charCodeAt(i + 2);
      const decodedChar = decodeComponentChar(highCharCode, lowCharCode);
      decoded += uriComponent.slice(lastIndex, i) + decodedChar;
      lastIndex = i + 3;
    }
  }
  return uriComponent.slice(0, startIndex) + decoded + uriComponent.slice(lastIndex);
}
const httpMethods = ["ACL", "BIND", "CHECKOUT", "CONNECT", "COPY", "DELETE", "GET", "HEAD", "LINK", "LOCK", "M-SEARCH", "MERGE", "MKACTIVITY", "MKCALENDAR", "MKCOL", "MOVE", "NOTIFY", "OPTIONS", "PATCH", "POST", "PROPFIND", "PROPPATCH", "PURGE", "PUT", "QUERY", "REBIND", "REPORT", "SEARCH", "SOURCE", "SUBSCRIBE", "TRACE", "UNBIND", "UNLINK", "UNLOCK", "UNSUBSCRIBE"];
//# sourceMappingURL=router.js.map