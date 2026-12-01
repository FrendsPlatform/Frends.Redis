# Changelog

## [2.1.0] - 2026-11-28

### Added

- Added Connection.CacheConnection (disabled by default) to reuse the Redis connection between executions. Cached connections are closed after one hour without use.

## [2.0.0] - 2026-11-09

### Changed

- Reordered the parameters to Input, Connection, Options.
- Changed the Task to target .NET 8
- Added support for cancelling the Task execution.
- Improved documentation examples for the result and error properties.
- **[Breaking Change]** Task rethrows now original exception instead of wrapping it in general exception.

## [1.2.0] - 2026-03-03

### Added

- Add support for Microsoft Entra ID

## [1.1.0] - 2025-07-31

### Changed

- Make default error message empty by default

## [1.0.0] - 2025-05-13

### Added

- Initial implementation
