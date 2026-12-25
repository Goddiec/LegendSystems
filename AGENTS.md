# BackOffice ERP development workflow

## Branches and approvals

- Treat `main` as the stable, tested, and approved ERP. Do all development on a separate branch.
- Verify and fetch the latest `main` before creating a branch for each independent task. Use `feature/` for new features, `fix/` for bug fixes, and `refactor/` for code improvements.
- Commit and push completed work to its dedicated branch. Create a draft pull request targeting `main`.
- Report the branch name, commit SHA, pull request URL, changed files, migration requirements, and test results.
- Wait for the owner to test the feature locally in Visual Studio. Correct reported issues on the same branch and provide the updated commit SHA and test results.
- Merge into `main` only after the owner explicitly approves the tested commit. Keep automatic merging disabled. Never force-push or delete `main`.

## Application and data boundaries

- Keep database backups, credentials, and confidential records outside Git. Review every staged file for sensitive content before committing.
- Never modify production databases.
- Preserve DevExpress 22.1.15.
- Create a new migration for schema or data changes. Preserve previously applied migrations, their version identities, and their checksums.
- Keep `Migrations__AutoApply=false` in the cloud development environment.
- Preserve JWT authentication and company database isolation, including `X-Company` routing.
