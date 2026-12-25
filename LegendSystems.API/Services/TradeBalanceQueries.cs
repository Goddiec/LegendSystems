namespace LegendSystems.API.Services;

internal static class TradeBalanceQueries
{
    internal const string Receivables = @"
                SELECT
                    h.doc_number AS InvoiceNumber,
                    h.customer AS CustomerCode,
                    c.Description AS CustomerName,
                    h.doc_number AS Reference,
                    h.sale_date AS InvoiceDate,
                    DATE_ADD(h.sale_date, INTERVAL COALESCE(t.days, 0) DAY) AS DueDate,
                    COALESCE(h.total_incl, 0) AS InvoiceAmount,
                    (
                        COALESCE(h.cash, 0) +
                        COALESCE(h.credit_card, 0) +
                        COALESCE(h.eft, 0) +
                        COALESCE(h.debit_card, 0) +
                        COALESCE(h.cheque, 0) +
                        COALESCE(h.voucher, 0) +
                        COALESCE(h.snap_scan, 0) +
                        COALESCE(h.zapper, 0) +
                        COALESCE(h.extra, 0) +
                        COALESCE(h.offline_card, 0) +
                        COALESCE(h.fnb_qr, 0) +
                        COALESCE(a.AllocatedAmount, 0)
                    ) AS AmountPaid,
                    COALESCE(h.total_incl, 0) -
                    (
                        COALESCE(h.cash, 0) +
                        COALESCE(h.credit_card, 0) +
                        COALESCE(h.eft, 0) +
                        COALESCE(h.debit_card, 0) +
                        COALESCE(h.cheque, 0) +
                        COALESCE(h.voucher, 0) +
                        COALESCE(h.snap_scan, 0) +
                        COALESCE(h.zapper, 0) +
                        COALESCE(h.extra, 0) +
                        COALESCE(h.offline_card, 0) +
                        COALESCE(h.fnb_qr, 0) +
                        COALESCE(a.AllocatedAmount, 0)
                    ) AS OutstandingAmount,
                    h.store AS StoreCode,
                    h.doc_type AS DocType
                FROM tblsalesheader h
                INNER JOIN tblcustomers c
                    ON c.Code = h.customer
                   AND c.Store = h.store
                LEFT JOIN tblterms t
                    ON c.terms = t.code
                LEFT JOIN
                (
                    SELECT
                        InvoiceNumber,
                        CustomerCode,
                        Store,
                        SUM(AllocatedAmount) AS AllocatedAmount
                    FROM tblreceiptallocations
                    WHERE Store = @store
                    GROUP BY InvoiceNumber, CustomerCode, Store
                ) a
                    ON a.InvoiceNumber = h.doc_number
                   AND a.CustomerCode = h.customer
                   AND a.Store = h.store
                WHERE h.store = @store
                  AND h.doc_type IN (1, 2)";

    internal const string Payables = @"
                SELECT
                    MIN(a.ID) AS id,
                    a.supplier_code AS supplierCode,
                    MAX(s.Description) AS supplierName,
                    a.invoice_number AS invoiceNumber,
                    MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.reference END) AS reference,
                    MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.invoice_date END) AS invoiceDate,
                    MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.due_date END) AS dueDate,
                    MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.sales_date END) AS salesDate,
                    MAX(COALESCE(a.invoice_amount, 0)) AS invoiceAmount,
                    SUM(CASE
                        WHEN EXISTS (
                            SELECT 1
                            FROM tblapprovalrequest ar
                            WHERE ar.RequestType = 'SUPPLIER_PAYMENT'
                              AND ar.SourceModule = 'Accounts Payable'
                              AND ar.SourceRecordId = a.ID
                              AND ar.Store = a.Store
                              AND ar.Status <> 'Approved'
                        ) THEN 0
                        ELSE COALESCE(a.admount_paid, 0)
                    END) AS amountPaid,
                    MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.username END) AS username
                FROM tblaccounttspayable AS a
                LEFT JOIN
                (
                    SELECT Code, MAX(Description) AS Description
                    FROM tblsuppliers
                    WHERE Store = @store
                    GROUP BY Code
                ) AS s ON s.Code = a.supplier_code
                WHERE a.Store = @store
                GROUP BY a.Store, a.supplier_code, a.invoice_number
                HAVING
                    MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.invoice_date END) IS NOT NULL
                    AND (@fromDate IS NULL OR
                         MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.invoice_date END) >= @fromDate)
                    AND (@toDate IS NULL OR
                         MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.invoice_date END) < DATE_ADD(@toDate, INTERVAL 1 DAY))
                    AND (
                        @search = '' OR
                        a.supplier_code LIKE @searchLike OR
                        MAX(s.Description) LIKE @searchLike OR
                        a.invoice_number LIKE @searchLike OR
                        MAX(CASE WHEN COALESCE(a.invoice_amount, 0) > 0 THEN a.reference END) LIKE @searchLike
                    )";
}
