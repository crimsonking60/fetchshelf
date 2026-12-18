# Private distribution: documentation and images for invited users only — plan

## Context

The repository is now private. What is still public:

- **The documentation site** on Read the Docs (`fetchshelf.readthedocs.io`) keeps serving the last built pages of every
  version. Read the Docs' community site can't make docs private.
- **The container images** at `ghcr.io/crimsonking60/fetchshelf`. A package's visibility is set apart from the
  repository's, so the images may still be public.
- **Links** to both, and to the repository's issues and Discussions, in `README.md`, `RELEASES.md`, `SECURITY.md`,
  `CONTRIBUTING.md` and `docs/`. The app itself links to neither (no update check, no docs link), so no code changes.

The goal: documentation and images for a small group, by invitation only, that can be withdrawn per person, at no or
little cost.

## Decision

1. **A free GitHub organization holds the repository**, and invited users are collaborators with the **Read** role.
   A personal account's private repository can only give collaborators write access; an organization gives Read.
   One invitation covers everything:
   - the documentation, as `docs/*.md` rendered on GitHub, screenshots included;
   - issues and Discussions, so "Getting help" keeps working;
   - the images, through the package inheriting the repository's access.
   Taking someone off the repository withdraws all of it at once.
2. **The images stay on GHCR, private**, under the organization: `ghcr.io/<org>/fetchshelf`.
3. **Read the Docs is removed.** `docs/` links point at the Markdown files in the repository instead.
4. **A docs site behind a login is optional, for later** (step 5): only if reading the guides on GitHub isn't good
   enough.

Not chosen:

- Read the Docs for Business (readthedocs.com): private docs from a private repository, but paid.
- GitHub Pages: private Pages need GitHub Enterprise Cloud.
- Shipping the user guide inside the image and serving it from Fetchshelf's pages: new work, kept as an idea.

## Steps

### 1. Take the public copies down (by hand, on the services)

- **Read the Docs:** delete the project (*Settings → Delete project*). That removes every version's pages and the
  GitHub webhook. Old pages drop out of search engines once they return 404; Google Search Console's *Removals* tool
  speeds that up.
- **GHCR:** on the package's *Package settings*, *Change visibility* to **Private**. Images already pulled by others
  can't be called back.

### 2. Move the repository to an organization (by hand, on GitHub)

1. Create a free organization.
2. Transfer the repository to it (*Settings → Transfer*). GitHub redirects the old repository URLs, including
   `git` remotes; local clones keep working, though `git remote set-url` is cleaner.
3. The container package doesn't move with the repository. The next push of an image under the organization's name
   creates a new package there (step 3). The old `ghcr.io/crimsonking60/fetchshelf` package is kept private until
   the invited users have switched, then deleted.
4. Check that GitHub Actions may write packages in the organization (*Organization settings → Actions → General →
   Workflow permissions*), and that branch protection and auto-merge carried over.
5. The account the work is done from (crimsonking60) needs admin or maintain rights in the organization, so that
   `gh pr merge --auto` and pushes to `main` keep working.

### 3. Point the repository at the new owner (PR)

One PR, after the transfer:

- **Workflows:** `IMAGE: ghcr.io/<org>/fetchshelf` and the `github.repository == '<org>/fetchshelf'` guards in
  `.github/workflows/edge-image.yml` and `release.yml`.
- **Image name in the docs:** `docs/getting-started.md`, `docs/configuration.md`, `docs/user-guide.md`,
  `docs/maintainer-guide.md`, the `RELEASES.md` header line, and any compose example.
- **Repository links:** `github.com/crimsonking60/fetchshelf` → `github.com/<org>/fetchshelf` in `SECURITY.md`,
  `CONTRIBUTING.md`, `docs/getting-started.md`, `docs/index.md` and `docs/contributors-guide.md`.
- **Pulling a private image:** a short section in `docs/getting-started.md`: `docker login ghcr.io` with a personal
  access token that has only `read:packages`, kept on the machine that pulls; how a pull fails without it.
- **Upgrading** in the next release's notes: change `image:` in the compose file to `ghcr.io/<org>/fetchshelf:…`, and
  log in to `ghcr.io` first.

### 4. Remove Read the Docs from the repository (same PR or a second one)

- Delete `.readthedocs.yaml`, `docs/conf.py` and `docs/requirements.txt`, unless step 5 is chosen, which keeps the
  Sphinx build.
- `README.md`: the links to `fetchshelf.readthedocs.io` (documentation site, Getting started, user guide, configuration
  reference, Getting help) become relative links to `docs/getting-started.md`, `docs/user-guide.md`,
  `docs/configuration.md` and `docs/user-guide.md#getting-help`. For a released version, the docs are those at its tag:
  `https://github.com/<org>/fetchshelf/blob/v2026.12.N/docs/…`.
- `docs/maintainer-guide.md`: the *Documentation site* section and the release steps about its versions are replaced
  with "the docs at the release's tag". Links in release notes point at `blob/<tag>/docs/…`.
- `RELEASES.md`: earlier sections keep their links as written (they are history); a note at the top says the
  documentation site is gone and the docs are in the repository at each tag.
- Check for Markdown that only Sphinx/MyST renders (directives, `{ref}` roles, anchors `conf.py` adds) and that
  shows badly on GitHub; fix what is found.

### 5. Optional: a docs site behind a login

Only if step 4's GitHub view isn't enough. **Cloudflare Pages with Cloudflare Access**:

- A workflow builds the Sphinx site (the files from step 4 are kept) on pushes to `main` and on tags, and publishes it
  to Cloudflare Pages: `latest` from `main`, a version per tag.
- Cloudflare Access lets in only listed email addresses, with a one-time code by email. It's free for small groups, and
  invited users need no GitHub account to read the docs.
- The Cloudflare API token is a repository secret. The list of addresses lives in Cloudflare, never in the repository.
- `README.md` and the maintainer guide link to the site instead of `docs/`.

## Inviting someone, after this

1. Organization → repository → *Collaborators and teams* → add with **Read**.
2. They accept, create a personal access token with `read:packages`, and `docker login ghcr.io` on their server.
3. They read the docs on GitHub (or, with step 5, are added in Cloudflare Access).

Withdrawing: remove them from the repository (and Cloudflare Access). Their pulled images keep running; new pulls fail.

## Points to watch

- **Package storage and transfer:** private packages count against the organization's free allowance. Every `edge`
  build adds a version: delete untagged versions now and then, or add a cleanup step to the edge workflow.
- **Dependabot, CI and the release workflow** run as before in a private repository, on the organization's free
  Actions minutes. Their use should be checked after the first weeks.
- **Old links** in release notes and issues to `fetchshelf.readthedocs.io` will be dead. That's accepted.

## Verification

- An anonymous `docker pull ghcr.io/<org>/fetchshelf:latest` fails; it works after `docker login` with a Read
  collaborator's token.
- A Read collaborator can open the repository, `docs/user-guide.md` with its screenshots, issues and Discussions, but
  can't push.
- `fetchshelf.readthedocs.io` returns 404.
- The edge workflow publishes `ghcr.io/<org>/fetchshelf:edge` from `main`; the next release publishes its version and
  `latest`.
- No `readthedocs.io` or `crimsonking60/fetchshelf` left outside `RELEASES.md` history
  (`grep -rn "readthedocs.io\|crimsonking60/fetchshelf" --exclude-dir=.git`).
