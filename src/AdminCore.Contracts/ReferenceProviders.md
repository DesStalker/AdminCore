# Contract for reference providers

An API v2 package can publish up to 16 entity types. Each type is scoped to its owning module ID. Declare the two capabilities under both `capabilities` and `capabilityPermissions`, and implement `IReferenceModule`. Existing packages without providers keep their contract. Install the updated Kernel before a package using the new broker methods.

```json
"referenceProviders": [{
  "entityType": "printer",
  "displayName": "Принтер",
  "searchCapability": "printers.reference-search",
  "lookupCapability": "printers.reference-lookup"
}]
```

The search handler receives `{query,limit}` and returns an array of `ReferenceItem`. The lookup handler receives `{entityId}` and returns one `ReferenceItem` or a not-found error. Serialize item properties as camelCase. Only `entityId`, `displayName` and optional `subtitle` enter the reference. Kernel supplies the canonical module ID, entity type and display label from the registered manifest. A caller must persist the authoritative lookup result before treating input as a valid selection.

Within a module invocation, use `call.Broker.ListReferenceProviders()`, `SearchReferencesAsync(query,ct)` and `ResolveReferenceAsync(new ReferenceKey(moduleId,entityType,entityId),ct)`. Discovery requires the caller's effective permissions for the module, search and lookup. Dispatch uses the installed manifest version and shares the enclosing lifecycle lock. Searches request up to 20 rows per provider and interleave their results up to 50. A failed provider is skipped, including cooperative timeouts after two seconds. Direct resolution reports failures to the caller. A module should also apply any object-specific visibility checks in its own search and lookup handlers.

The independent `tests/fixture/ReferenceFixture` package registers `reference-fixture/room`. It reads room records from its own PostgreSQL database. It can be installed after Tasks has been built and removed after testing.

### RC.3

Reference providers can declare a localized plural `categoryName` and an `icon` token. The broker reports both via `ListReferenceProviders()`. Existing providers keep their original display name and use the generic icon. Client renderers map tokens to their own trusted icons. The broker overload `SearchReferencesAsync(query, moduleId, entityType, ct)` scopes a search to one permitted provider and reports its unavailability explicitly. The existing unscoped overload continues searching other permitted providers if one fails.

### RC.3.1

The broker also sets `ModuleReference.Icon` on every search and lookup result from the registered provider. Missing or unknown tokens render with the generic module icon. The positional constructor is unchanged. A module that needs the new property implements `IInlineReferenceModule`, so an older host rejects the package during preparation.
