# Changelog

## [3.1.0] - 2026-11-27

### Added

- Added Connection.CacheConnection (disabled by default) to reuse the Redis connection between executions. Cached connections are closed after one hour without use.

## [3.0.0] - 2026-11-09

### Changed

- Updated the task to target .NET 8.
- **[Breaking Change]** Original exceptions are now rethrown instead of being wrapped in a new exception.

## [2.0.0] - 2026-03-03

### Changed

- Changed result values to distinguish between supported values (string, hash, set, list)
- **[Breaking Change]** Renamed Result.Value to Result.StringValue to distinguish between other values

### Added

- Added support for MicrosoftEntraId Authentication

## [1.1.0] - 2025-07-31

### Changed

- Make default error message empty by default

## [1.0.0] - 2025-05-13

### Changed

- Initial implementation
