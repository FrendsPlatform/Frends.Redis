# Changelog

## [1.4.0] - 2026-11-28

### Added

- Added Connection.CacheConnection (disabled by default) to reuse the Redis connection between executions. Cached connections are closed after one hour without use.

## [1.3.0] - 2026-11-10

### Changed

- Updated the task to .NET 8, improved failure handling, and added support for cancellation requests.

## [1.2.0] - 2026-03-03

### Added

- Add support for Microsoft Entra ID

## [1.1.0] - 2025-07-31

### Changed

- Make default error message empty by default

## [1.0.0] - 2025-05-13

### Changed

- Initial implementation
