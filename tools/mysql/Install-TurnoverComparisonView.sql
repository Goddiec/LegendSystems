-- DBA maintenance script. Select and verify the approved company schema before running.
-- The view uses SQL SECURITY INVOKER. Run once per company and reinstall when its definition changes.
CREATE OR REPLACE
                                            SQL SECURITY INVOKER
                                            VIEW view_turnover_monthly_new AS

                                            WITH MonthlyData AS
                                            (
                                                SELECT
                                                    s.store,
                                                    COALESCE(NULLIF(TRIM(m.alias), ''), m.description) AS storename,

                                                    CAST(
                                                        DATE_FORMAT(MIN(s.sale_date), '%Y-%m-01')
                                                        AS DATE
                                                    ) AS sale_date,

                                                    YEAR(s.sale_date) AS year,
                                                    MONTH(s.sale_date) AS month,
                                                    MONTHNAME(MIN(s.sale_date)) AS monthname,

                                                    COUNT(s.ID) AS number_of_sales,

                                                    AVG(
                                                        COALESCE(s.total_incl, 0) -
                                                        COALESCE(s.total_tax, 0)
                                                    ) AS average_sale_value,

                                                    SUM(
                                                        COALESCE(s.total_incl, 0) -
                                                        COALESCE(s.total_tax, 0)
                                                    ) AS total_sales_value,

                                                    SUM(
                                                        COALESCE(s.total_incl, 0) -
                                                        COALESCE(s.total_tax, 0)
                                                    ) / NULLIF(COUNT(s.ID), 0) AS average_number_of_sales,

                                                    SUM(COALESCE(s.discount, 0)) AS total_discount,
                                                    SUM(COALESCE(s.total_tax, 0)) AS total_tax,

                                                    SUM(
                                                        COALESCE(s.cash, 0) -
                                                        COALESCE(s.change_amnt, 0)
                                                    ) AS cash,

                                                    SUM(COALESCE(s.credit_card, 0)) AS credit_card,
                                                    SUM(COALESCE(s.eft, 0)) AS eft,
                                                    SUM(COALESCE(s.debit_card, 0)) AS debit_card,
                                                    SUM(COALESCE(s.cheque, 0)) AS cheque,
                                                    SUM(COALESCE(s.voucher, 0)) AS voucher,
                                                    SUM(COALESCE(s.account, 0)) AS account,

                                                    CASE
                                                        WHEN COUNT(DISTINCT c.Category) = 1
                                                        THEN MIN(c.Category)
                                                        ELSE NULL
                                                    END AS CustomerCategory,

                                                    m.CurrencySymbol

                                                FROM tblsalesheader s

                                                INNER JOIN tblmultistore m
                                                    ON s.store = m.Code

                                                INNER JOIN tblcustomers c
                                                    ON s.customer = c.Code
                                                    AND s.store = c.Store

                                                WHERE s.doc_type IN (1, 2)

                                                  AND EXISTS
                                                  (
                                                      SELECT 1
                                                      FROM tblreportcustomercategory rc
                                                      WHERE rc.code = c.Category
                                                  )

                                                GROUP BY
                                                    s.store,
                                                    m.alias,
                                                    m.description,
                                                    m.CurrencySymbol,
                                                    YEAR(s.sale_date),
                                                    MONTH(s.sale_date)
                                            ),

                                            GrowthCalc AS
                                            (
                                                SELECT
                                                    MonthlyData.*,

                                                    LAG(total_sales_value, 1) OVER
                                                    (
                                                        PARTITION BY store, year
                                                        ORDER BY month
                                                    ) AS prev_month_sales

                                                FROM MonthlyData
                                            )

                                            SELECT
                                                store,
                                                storename,
                                                year,
                                                month,
                                                monthname,
                                                number_of_sales,
                                                average_sale_value,
                                                total_sales_value,
                                                average_number_of_sales,
                                                total_discount,
                                                total_tax,
                                                cash,
                                                credit_card,
                                                eft,
                                                debit_card,
                                                cheque,
                                                voucher,
                                                account,
                                                COALESCE(prev_month_sales, 0) AS prev_month_sales,
                                                sale_date,
                                                CustomerCategory,
                                                CurrencySymbol,

                                                COALESCE(
                                                    ROUND(
                                                        (total_sales_value - prev_month_sales)
                                                        / NULLIF(prev_month_sales, 0) * 100,
                                                        2
                                                    ),
                                                    0
                                                ) AS growth_percentage

                                            FROM GrowthCalc;
SELECT DATABASE() AS company_schema;
SELECT * FROM view_turnover_monthly_new LIMIT 1;
