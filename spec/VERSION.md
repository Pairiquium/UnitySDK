# Vendored spec version

These files are vendored from [`Pairiquium/API-Specs`](https://github.com/Pairiquium/API-Specs), pinned to:

- Tag: `v1.3.1` (spec version `1.3.0`; the tag adds the webhook-signing section of `PROTOCOL.md` on top of `v1.3.0`)
- Commit: `9b5e48a090deb70043b3c7f56a90155af7be1577`

Do not hand-edit `openapi.json`, `asyncapi.json`, or `PROTOCOL.md` here. To pick up a new spec version, re-vendor from the matching tag in `API-Specs` and bump this file.

> **Pending:** SDK 1.3.0 implements `resume_party`, `create_party` `payload.persistent`, `PARTY_UPDATE` `persistent` / `members[].online`, `PARTY_MEMBER_OFFLINE`, `PARTY_SKILL_SPREAD_TOO_WIDE` and `TENANT_CLOSED`, which are in Pairiquium's `specs/asyncapi.json` but not yet in a published API-Specs tag (latest is `v1.3.1`). Re-vendor from the tag that includes them (published automatically after the Pairiquium production release) and update this file before releasing 1.3.0.
