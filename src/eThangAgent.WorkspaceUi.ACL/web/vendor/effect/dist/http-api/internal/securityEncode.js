import * as HttpClientRequest from "../../http/HttpClientRequest.js";
import * as Redacted from "../../Redacted.js";
/** @internal */
export const securityEncode = (self, security, credential) => {
  switch (security._tag) {
    case "Basic":
      {
        const {
          password,
          username
        } = credential;
        return HttpClientRequest.basicAuth(self, username, password);
      }
    case "Http":
      return HttpClientRequest.setHeader(self, "authorization", `${security.scheme} ${Redacted.value(credential)}`);
    case "ApiKey":
      {
        const value = credential;
        if (security.in === "header") return HttpClientRequest.setHeader(self, security.key, Redacted.value(value));
        if (security.in === "query") return HttpClientRequest.setUrlParam(self, security.key, value);
        return HttpClientRequest.setHeader(self, "cookie", setCookie(self.headers.cookie, security.key, encodeURIComponent(Redacted.value(value))));
      }
  }
};
const setCookie = (header, name, value) => {
  const pairs = (header ?? "").split(";").map(pair => pair.trim()).filter(pair => pair !== "" && pair.split("=", 1)[0].trim() !== name);
  pairs.push(`${name}=${value}`);
  return pairs.join("; ");
};
//# sourceMappingURL=securityEncode.js.map