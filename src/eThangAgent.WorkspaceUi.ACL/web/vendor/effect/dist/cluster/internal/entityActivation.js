import * as Context from "../../Context.js";
/** The entity lifetime, shared by all handler rebuilds within an activation. @internal */
export class CurrentActivationScope extends /*#__PURE__*/Context.Service()("effect/cluster/internal/CurrentActivationScope") {}
/** Opens when the activation retires and stops accepting new requests. @internal */
export class CurrentRetirementLatch extends /*#__PURE__*/Context.Service()("effect/cluster/internal/CurrentRetirementLatch") {}
//# sourceMappingURL=entityActivation.js.map