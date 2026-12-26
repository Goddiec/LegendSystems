# Intelligence personalization and acceptance

## Delivery by stage

1. **Core** uses the authenticated operational company session to resolve the local ERP user. V081 adds private birthday and employment dates and daily presentation history. The dashboard loads asynchronously. Self-service preferences are in Profile, and dates can be maintained separately through User Accounts after the user exists.
2. **Holidays and events** calculate South African statutory holidays without outbound calls. Upcoming configured events and observances are database-independent and use server configuration. The dashboard presents only current and upcoming authorized items.
3. **Company celebrations** include company- and store-scoped birthday sharing, work anniversaries, configured announcements and store/group visibility rules. Event administration currently uses trusted server configuration. Interactive event CRUD, previews, image upload and wishes are pending. No general ERP notification service suitable for wishes was found.
4. **Intelligence** routes event questions to a deterministic backend service. Financial searches, attachments, charts and the existing Learning Centre retain their normal routes. UI checks are synthetic and do not authenticate through the real Visual Studio ERP shell.

## Company migration and privacy

Company migration V081 adds nullable DATE columns date_of_birth and employment_date, and TINYINT(1) flags share_birthday, share_work_anniversary and celebrations_enabled to tblusers. Both sharing flags default to 0; personal celebrations default to 1. Existing first_name and description are reused. No date is inferred or defaulted. The migration checks each field independently and creates tblcelebrationhistory using an idempotent statement. New company provisioning calls the same schema routine. Historical migrations and the central authentication database are unchanged.

The history primary key is local ERP user ID, local calendar date and celebration kind within the company database. A successful first insert claims the birthday presentation. Dismissal is recorded separately, and the daily greeting remains visible. A failed browser render after it claims the presentation does not cause a replay that day. Birthday animation is silent and respects reduced motion. The browser rechecks the welcome when it regains visibility and at five-minute intervals while the intro is open.

Colleague announcements include the display name and event date. They exclude blocked users and require both explicit opt-in and a shared assigned store. The dashboard does not expose birth years, private dates, ages or unrelated directory fields. Private self-service dates are available only to the current user, and the existing ERPUserAccount permission grants access to the separate account maintenance route. The latter can edit dates without altering the user's sharing choices. General directory routes retain their existing projections.

## Regional and holiday settings

The region is resolved field by field from a single assigned store's explicit override, then the company setting, then the system default. Timezone also falls back to the company's existing Intelligence timezone before the system default or UTC. Multiple assigned stores use the company settings because there is no verified primary store selector for this screen. No country is inferred if none is configured. Company configuration can choose March 1 for February 29 birthdays in non-leap years; the default is February 28.

Example entries for centrally registered company ID 42:

| Configuration key | Example |
| --- | --- |
| Personalization__Companies__42__Country | ZA |
| Personalization__Companies__42__TimeZone | Africa/Johannesburg |
| Personalization__Companies__42__Stores__001__Country | ZA |
| Personalization__Companies__42__Stores__001__TimeZone | Africa/Johannesburg |
| Personalization__Companies__42__FebruaryBirthdayOnMarchFirst | true |

South Africa is the only implemented statutory calendar. Fixed and Easter-related dates follow the [government holiday calendar](https://www.gov.za/about-sa/public-holidays) and [Public Holidays Act](https://www.gov.za/sites/default/files/gcis_document/201409/act36of1994.pdf). Sunday holidays retain the original date and add the Monday observation. The [2024 election proclamation](https://www.gov.za/documents/notices/public-holidays-act-declaration-29-may-2024-public-holiday-23-feb-2024) is included as a verified historical exception. This is not a complete historical archive of special declarations. There is no remote holiday API and no verification of future exceptional declarations until an official source is published and configured.

For a verified declaration or correction, use Personalization__Companies__42__HolidayOverrides__0__Country, __Date, __Title, __Source and __VerifiedOn. Dates use YYYY-MM-DD and Source must be an HTTPS reference. Set __Replace to true to replace entries on that date; a blank title with Replace suppresses the date. Confirm the source and date before publishing via server settings.

## Configured occasions and events

Create a server configuration record under Personalization__Companies__42__Events__0. Set Date (YYYY-MM-DD), Title, and Published=true. Optional fields are Message, Type (announcement, observance or companyEvent), Annual (true for annual recurrence), Country, Store and GroupId. If both Store and GroupId are set, both restrictions apply. A country-specific record requires the resolved country to match. Use observance for nonstatutory special occasions. Relative weekday recurrence, all-day visibility windows beyond the event date, and interactive publishing are pending.

## API and grants

| Route under /api/personalization | Access |
| --- | --- |
| GET dashboard, GET holidays, POST question | Validated company session, no financial permission required |
| GET/PUT preferences | Current validated ERP user only |
| POST birthday/shown, POST birthday/dismiss | Current user's birthday on the configured local date |
| GET/PUT user/{code}/dates | ERPUserAccount; separate from general user listing |

The application uses the registered operational company account for preferences, user maintenance and daily history. The company migration account needs the usual ALTER and CREATE privileges to apply V081. The operational account needs SELECT on the relevant tblusers, tbluserstores and history records, UPDATE on the listed tblusers fields, and INSERT/UPDATE on tblcelebrationhistory. Deployments with granular grants may need to add those privileges to their existing operational role. The dedicated Intelligence read-only account acquires no new grant. No new ERP group permission or licensing rule is introduced.

## Retest locally

Pull feature/backoffice-intelligence and build both projects in Visual Studio. Use an approved disposable Demo copy and apply V081 with the existing company migration workflow. Configure ZA and the company timezone for holiday testing. Open Profile → Preferences, set optional dates, toggle sharing and save, then return to Intelligence. Try "Is today my birthday?", "Who has a birthday tomorrow?", "When is the next public holiday?" and "What events are happening this week?" with a non-financial user. Confirm a blocked or opted-out colleague is absent. Reopen the workspace or use a second authenticated browser after dismissal. Use configured fixtures or an injected clock for date cases.

The focused disposable MySQL suite exercises partial and repeated migration application, private defaults, local greeting, scoped birthdays and events, presentation state across connections and clearing preferences. Browser checks use synthetic responses to exercise responsive light/dark layouts, dismissal and reduced motion. Authenticated ERP shell testing, cross-device login, end-to-end administrative edits and new-company provisioning remain manual acceptance cases. No live company data was used.
