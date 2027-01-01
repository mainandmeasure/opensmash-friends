Fix catalog source links and Steam-wrapped feed imports.

- Resolve Steam outbound-link wrappers before fetching and parsing catalog feeds.
- Read Hydra downloads/uris indexes used by the SteamRIP source.
- Route NXbrew, Romslab Switch, and Ziperto homepage entries to their RSS endpoints while preserving custom query filters.
- Reject unsafe wrapped URLs and excessive wrapper nesting.

Verified: source-link regression tests and live retrieval of NXbrew, Romslab, and the SteamRIP Hydra index. Ziperto continues to return HTTP 403 from its server; this update does not claim to resolve that restriction or David's machine-specific TLS errors.

Release validation: full foundation suite passed. The Steam/modded-lobby suite passed on its built-in retry after timing failures on its first attempt. No manual multiplayer match was performed for this catalog-only patch.
