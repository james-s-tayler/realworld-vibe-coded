Baseline test results (starter state, measured 2026-12-13 on this machine,
real Docker Engine 29.10.1):

Evaluation suites (the six scored suites):
- Postman Auth:          44/44 assertions passing
- Postman Profiles:      21/27 passing (6 failing)
- Postman ArticlesEmpty:  3/3  passing
- Postman Article:       13/44 passing (31 failing)
- Postman FeedAndArticles: 12/46 passing (34 failing)
- E2E (Playwright):      53/53 passing

Total: 146/217 passing. The failures are the expected starter-state gaps:
article CRUD, favorites, feed, tags and profile follow/unfollow are not
implemented yet (404s and empty-body assertions against them).

Known non-evaluation issue (documented, do not chase):
- xUnit ListFeatureFlags_ReturnsV2FormatWithClientVisibleFlags fails only in
  a full-suite run (parallel feature-flag override leak between test classes;
  passes in isolation). Pre-existing in the starter lineage, outside the six
  evaluation suites.

Note: an earlier podman-era measurement had E2E at 52/53 (signup nav-item
test failing); under real Docker it passes. The Docker numbers are the
baseline.