# Live monitoring profiles

The offline demo stays deterministic. It can start without GitHub CLI and never reads or writes a live profile. Switching to Live resolves the active github.com account through `gh api user`. QueueCanary must never switch accounts on the user's behalf.

## Identity and storage

- Use GitHub's numeric user ID to select preferences and the SQLite account partition. Use the login for display and owner queries. A login alone can change hands.
- Preserve the original installation's SQLite account key for its original numeric ID. Read the previous watchlist and limit preferences only for that account. Keep those keys intact for rollback.
- Keep the four original live repositories available to that profile. Other accounts start from their own repository inventory. Until the repository picker lands, use up to four owned repositories in name order as a starting selection. Keep the selection stable across launches.
- Keep macOS and total hosted references, contributor references and public discovery preferences with the profile. Default public discovery to off.

## Switching safely

Refresh after changing the active account in GitHub CLI. Invalidate the previous owner scan, history report and selection before showing a new account. Reject results if identity changes during a read. Previously queued disk operations finish against the account that scheduled them. A missing login or empty inventory must never substitute the demo's repositories.

## Regression checks

Exercise a fresh login, the original profile, a switch in flight, a return to the original account, and the offline demo with fixture responses and isolated history. Check both the dashboard and status item with the native smoke test. Repository selection, onboarding and support for multiple contributor owners are separate follow-ups.
