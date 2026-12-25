INSERT INTO tblmodules (module_code,module_name,category_id,display_order)
SELECT 'bankfeeds','Bank Feeds',id,130 FROM tblmodulecategories WHERE category_name='Finance & Analytics'
ON DUPLICATE KEY UPDATE tblmodules.id=tblmodules.id;
