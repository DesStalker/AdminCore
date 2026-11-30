/** Version 1. The shell assigns client before connecting a module's custom element. */
interface AdminCoreModuleClient {
  readonly context: unknown;
  /** Aborted by the host when this particular mount loses access or is detached. */
  readonly signal?: AbortSignal;
  /** Open a declared, currently permitted extension of this package. */
  openExtension?(extensionId: string): Promise<void>;
  /** Set the indicator on this mount's toolbar trigger. Zero hides the badge. */
  setBadge?(count: number): void;
  /** Display name from the current user's module catalog. */
  moduleName?(id: string): string | undefined;
  isFeatureVisible(featureId: string): boolean;
  can(permission: string): boolean;
  hasCapability(moduleId:string, capability:string):boolean;
  navigate(moduleId: string, context: unknown): Promise<void>;
  invoke<T>(action: string, input?: unknown): Promise<T>;
}

interface AdminCoreModuleElement extends HTMLElement {
  client: AdminCoreModuleClient;
  refresh?(): Promise<void>;
}
