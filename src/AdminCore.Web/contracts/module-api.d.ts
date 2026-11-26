/** Version 1. The shell assigns client before connecting a module's custom element. */
interface AdminCoreModuleClient {
  readonly context: unknown;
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
