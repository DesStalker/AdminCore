/** Version 1. The shell assigns client before connecting a module's custom element. */
interface AdminCoreModuleClient {
  invoke<T>(action: string, input?: unknown): Promise<T>;
}

interface AdminCoreModuleElement extends HTMLElement {
  client: AdminCoreModuleClient;
}
