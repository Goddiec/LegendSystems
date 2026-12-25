# Company Audit Trail

Apply company migration V085 through the existing migration runner before testing product saves. It creates the audit table and four user-group permissions, all disabled by default. Grant view and detail permissions deliberately to the relevant groups.

This draft records product creation and allowlisted product changes in the same transaction as the save. It is company- and store-scoped. Audit detail payloads omit purchase cost and credentials. Platform security and administration continue using the central audit log.

There is no ordinary audit modification endpoint. The installation MySQL account still controls company tables and can alter or remove records directly. For an independently verifiable record, use separately controlled external log retention and monitor database administration access.

The transaction-linked coverage also includes saving sales and supplier documents, posting inter-branch transfers, posting journal batches, saving cashbook batches and receipts, and recording approval decisions. Transfers create one summary for each participating store, without exposing the other store in either summary. Business operation summaries omit amounts, comments and payment details.

Excel and PDF export the currently selected 50-row page with the same scope and filters as the list. Export requires the view and export permissions. The export contains event summaries and omits change snapshots.

Run the focused disposable MySQL check with `Invoke-DisposableMySqlTests.ps1 -Configuration Release -ReceiptChecksOnly` from the Central Auth test directory after building that test project. The check covers repeatable V085 DDL, the receipt write and duplicate rejection, snapshot redaction, rollback, export permissions and file generation.

Broader event coverage, durable processing for non-critical events, full workflow acceptance and live performance measurements remain pending.
