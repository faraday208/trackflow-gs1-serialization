using Trackflow.Client.Services;
using Trackflow.Shared.DTOs;
using Trackflow.Shared.Enums;

namespace Trackflow.Client.Forms;

public class MainForm : Form
{
    private readonly ApiClient _apiClient;
    private readonly Label _statusLabel;
    private readonly Panel _contentPanel;

    public MainForm()
    {
        _apiClient = new ApiClient();

        Text = "Trackflow - Serialization System";
        Size = new Size(1024, 768);
        StartPosition = FormStartPosition.CenterScreen;

        // Menu Panel
        var menuPanel = new Panel
        {
            Dock = DockStyle.Left,
            Width = 250,
            BackColor = Color.FromArgb(45, 45, 48)
        };

        var titleLabel = new Label
        {
            Text = "TRACKFLOW",
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 16, FontStyle.Bold),
            Location = new Point(20, 20),
            AutoSize = true
        };
        menuPanel.Controls.Add(titleLabel);

        var btnCustomers = CreateMenuButton("Customers", 80);
        btnCustomers.Click += async (s, e) => await ShowCustomersAsync();
        menuPanel.Controls.Add(btnCustomers);

        var btnProducts = CreateMenuButton("Products", 130);
        btnProducts.Click += async (s, e) => await ShowProductsAsync();
        menuPanel.Controls.Add(btnProducts);

        var btnWorkOrders = CreateMenuButton("Work Orders", 180);
        btnWorkOrders.Click += async (s, e) => await ShowWorkOrdersAsync();
        menuPanel.Controls.Add(btnWorkOrders);

        var btnSettings = CreateMenuButton("Settings", menuPanel.Height - 60);
        btnSettings.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
        btnSettings.Click += (s, e) => ShowSettingsPage();
        menuPanel.Controls.Add(btnSettings);

        // Status Bar
        _statusLabel = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 30,
            BackColor = Color.FromArgb(0, 122, 204),
            ForeColor = Color.White,
            Text = "  Ready",
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI", 10)
        };

        // Content Panel
        _contentPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            Padding = new Padding(20)
        };

        Controls.Add(_contentPanel);
        Controls.Add(menuPanel);
        Controls.Add(_statusLabel);

        Load += (s, e) => ShowSettingsPage();
    }

    private Button CreateMenuButton(string text, int top)
    {
        return new Button
        {
            Text = text,
            Location = new Point(10, top),
            Size = new Size(230, 40),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(62, 62, 66),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 10),
            Cursor = Cursors.Hand
        };
    }

    private void SetStatus(string message)
    {
        _statusLabel.Text = $"  {message}";
    }

    private void ClearContent()
    {
        _contentPanel.Controls.Clear();
    }

    private async Task ShowHealthAsync()
    {
        ClearContent();
        SetStatus("Checking system status...");

        try
        {
            var health = await _apiClient.GetHealthAsync();

            var titleLabel = new Label
            {
                Text = "System Status",
                Font = new Font("Segoe UI", 18, FontStyle.Bold),
                Location = new Point(20, 20),
                AutoSize = true
            };
            _contentPanel.Controls.Add(titleLabel);

            var statusLabel = new Label
            {
                Text = $"Overall Status: {health?.Status ?? "Unknown"}",
                Font = new Font("Segoe UI", 14),
                ForeColor = health?.Status == "Healthy" ? Color.Green : Color.Red,
                Location = new Point(20, 70),
                AutoSize = true
            };
            _contentPanel.Controls.Add(statusLabel);

            int y = 120;
            if (health?.Checks != null)
            {
                foreach (var check in health.Checks)
                {
                    var checkLabel = new Label
                    {
                        Text = $"• {check.Name}: {check.Status} ({check.Duration})",
                        Font = new Font("Segoe UI", 11),
                        ForeColor = check.Status == "Healthy" ? Color.DarkGreen : Color.DarkRed,
                        Location = new Point(40, y),
                        AutoSize = true
                    };
                    _contentPanel.Controls.Add(checkLabel);
                    y += 30;

                    if (!string.IsNullOrEmpty(check.Exception))
                    {
                        var exLabel = new Label
                        {
                            Text = $"  Error: {check.Exception}",
                            Font = new Font("Segoe UI", 9),
                            ForeColor = Color.Red,
                            Location = new Point(60, y),
                            AutoSize = true
                        };
                        _contentPanel.Controls.Add(exLabel);
                        y += 25;
                    }
                }
            }

            SetStatus($"System status: {health?.Status}");
        }
        catch (Exception ex)
        {
            ShowError("API connection error", ex.Message);
        }
    }

    private void ShowSettingsPage()
    {
        ClearContent();
        SetStatus("Settings");

        var titleLabel = new Label
        {
            Text = "Settings",
            Font = new Font("Segoe UI", 18, FontStyle.Bold),
            Location = new Point(20, 20),
            AutoSize = true
        };
        _contentPanel.Controls.Add(titleLabel);

        // API connection section
        var apiGroupBox = new GroupBox
        {
            Text = "API Connection",
            Location = new Point(20, 70),
            Size = new Size(500, 120),
            Font = new Font("Segoe UI", 10)
        };

        var lblApiUrl = new Label
        {
            Text = "API URL:",
            Location = new Point(15, 30),
            AutoSize = true
        };
        apiGroupBox.Controls.Add(lblApiUrl);

        var txtApiUrl = new TextBox
        {
            Text = _apiClient.BaseUrl,
            Location = new Point(15, 55),
            Size = new Size(350, 25)
        };
        apiGroupBox.Controls.Add(txtApiUrl);

        var btnTestConnection = new Button
        {
            Text = "Test Connection",
            Location = new Point(375, 53),
            Size = new Size(110, 28),
            BackColor = Color.FromArgb(0, 122, 204),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Cursor = Cursors.Hand
        };
        btnTestConnection.Click += async (s, e) =>
        {
            try
            {
                btnTestConnection.Enabled = false;
                btnTestConnection.Text = "Testing...";

                var testUrl = txtApiUrl.Text.Trim();
                var health = await _apiClient.TestConnectionAsync(testUrl);
                MessageBox.Show(
                    $"Connection successful!\n\nSystem Status: {health?.Status ?? "Unknown"}",
                    "Success",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"Connection error:\n{ex.Message}",
                    "Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            finally
            {
                btnTestConnection.Enabled = true;
                btnTestConnection.Text = "Test Connection";
            }
        };
        apiGroupBox.Controls.Add(btnTestConnection);

        _contentPanel.Controls.Add(apiGroupBox);

        // System status section
        var healthGroupBox = new GroupBox
        {
            Text = "System Status",
            Location = new Point(20, 210),
            Size = new Size(500, 100),
            Font = new Font("Segoe UI", 10)
        };

        var lblHealthStatus = new Label
        {
            Text = "Loading...",
            Location = new Point(15, 30),
            AutoSize = true
        };
        healthGroupBox.Controls.Add(lblHealthStatus);

        _contentPanel.Controls.Add(healthGroupBox);

        // Load system status asynchronously
        _ = LoadHealthStatusAsync(lblHealthStatus);
    }

    private async Task LoadHealthStatusAsync(Label lblHealthStatus)
    {
        try
        {
            var health = await _apiClient.GetHealthAsync();
            var status = health?.Status ?? "Unknown";
            var dbCheck = health?.Checks?.FirstOrDefault(c => c.Name == "database");
            var dbStatus = dbCheck?.Status ?? "Unknown";

            lblHealthStatus.Text = $"API: {status}  |  Database: {dbStatus}";
            lblHealthStatus.ForeColor = status == "Healthy" ? Color.DarkGreen : Color.Red;
        }
        catch
        {
            lblHealthStatus.Text = "Could not connect";
            lblHealthStatus.ForeColor = Color.Red;
        }
    }

    private async Task ShowCustomersAsync()
    {
        ClearContent();
        SetStatus("Loading customers...");

        try
        {
            var customers = await _apiClient.GetCustomersAsync();

            var titleLabel = new Label
            {
                Text = "Customers",
                Font = new Font("Segoe UI", 18, FontStyle.Bold),
                Location = new Point(20, 20),
                AutoSize = true
            };
            _contentPanel.Controls.Add(titleLabel);

            var btnNewCustomer = new Button
            {
                Text = "+ New Customer",
                Location = new Point(_contentPanel.Width - 170, 20),
                Size = new Size(130, 35),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = Color.FromArgb(0, 122, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnNewCustomer.Click += (s, e) => ShowNewCustomerForm();
            _contentPanel.Controls.Add(btnNewCustomer);

            var btnEdit = new Button
            {
                Text = "Edit",
                Location = new Point(_contentPanel.Width - 420, 20),
                Size = new Size(100, 35),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _contentPanel.Controls.Add(btnEdit);

            var btnDelete = new Button
            {
                Text = "Delete",
                Location = new Point(_contentPanel.Width - 310, 20),
                Size = new Size(100, 35),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = Color.FromArgb(220, 53, 69),
                ForeColor = Color.White
            };
            _contentPanel.Controls.Add(btnDelete);

            var grid = new DataGridView
            {
                Location = new Point(20, 70),
                Size = new Size(_contentPanel.Width - 60, _contentPanel.Height - 100),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None
            };

            grid.Columns.Add("Id", "ID");
            grid.Columns["Id"]!.Visible = false;
            grid.Columns.Add("CompanyName", "Company Name");
            grid.Columns.Add("GLN", "GLN");
            grid.Columns.Add("Description", "Description");

            foreach (var c in customers)
            {
                grid.Rows.Add(c.Id, c.CompanyName, c.GLN, c.Description!); // null is a valid cell value; the .NET 10 annotation of Rows.Add is stricter than the behaviour
            }

            _contentPanel.Controls.Add(grid);

            btnEdit.Click += (s, e) =>
            {
                if (grid.SelectedRows.Count > 0)
                {
                    var row = grid.SelectedRows[0];
                    var customer = new CustomerDto
                    {
                        Id = Guid.Parse(row.Cells["Id"].Value?.ToString() ?? ""),
                        CompanyName = row.Cells["CompanyName"].Value?.ToString() ?? "",
                        GLN = row.Cells["GLN"].Value?.ToString() ?? "",
                        Description = row.Cells["Description"].Value?.ToString()
                    };
                    var form = new NewCustomerForm(_apiClient, customer);
                    if (form.ShowDialog() == DialogResult.OK)
                    {
                        _ = ShowCustomersAsync();
                    }
                }
            };

            btnDelete.Click += async (s, e) =>
            {
                if (grid.SelectedRows.Count > 0)
                {
                    var id = Guid.Parse(grid.SelectedRows[0].Cells["Id"].Value?.ToString() ?? "");
                    var companyName = grid.SelectedRows[0].Cells["CompanyName"].Value?.ToString();

                    var result = MessageBox.Show(
                        $"Are you sure you want to delete customer \"{companyName}\"?",
                        "Confirm Delete",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);

                    if (result == DialogResult.Yes)
                    {
                        try
                        {
                            await _apiClient.DeleteCustomerAsync(id);
                            await ShowCustomersAsync();
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show($"Delete error: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                    }
                }
            };

            SetStatus($"{customers.Count} customers listed");
        }
        catch (Exception ex)
        {
            ShowError("Failed to load customers", ex.Message);
        }
    }

    private async Task ShowProductsAsync()
    {
        ClearContent();
        SetStatus("Loading products...");

        try
        {
            var products = await _apiClient.GetProductsAsync();

            var titleLabel = new Label
            {
                Text = "Products",
                Font = new Font("Segoe UI", 18, FontStyle.Bold),
                Location = new Point(20, 20),
                AutoSize = true
            };
            _contentPanel.Controls.Add(titleLabel);

            var btnNewProduct = new Button
            {
                Text = "+ New Product",
                Location = new Point(_contentPanel.Width - 170, 20),
                Size = new Size(130, 35),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = Color.FromArgb(0, 122, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnNewProduct.Click += (s, e) => ShowNewProductForm();
            _contentPanel.Controls.Add(btnNewProduct);

            var btnEdit = new Button
            {
                Text = "Edit",
                Location = new Point(_contentPanel.Width - 420, 20),
                Size = new Size(100, 35),
                Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            _contentPanel.Controls.Add(btnEdit);

            var btnDelete = new Button
            {
                Text = "Delete",
                Location = new Point(_contentPanel.Width - 310, 20),
                Size = new Size(100, 35),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = Color.FromArgb(220, 53, 69),
                ForeColor = Color.White
            };
            _contentPanel.Controls.Add(btnDelete);

            var grid = new DataGridView
            {
                Location = new Point(20, 70),
                Size = new Size(_contentPanel.Width - 60, _contentPanel.Height - 100),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None
            };

            grid.Columns.Add("Id", "ID");
            grid.Columns["Id"]!.Visible = false;
            grid.Columns.Add("CustomerId", "CustomerId");
            grid.Columns["CustomerId"]!.Visible = false;
            grid.Columns.Add("Name", "Product Name");
            grid.Columns.Add("GTIN", "GTIN");
            grid.Columns.Add("CustomerName", "Customer");

            foreach (var p in products)
            {
                grid.Rows.Add(p.Id, p.CustomerId, p.Name, p.GTIN, p.CustomerName);
            }

            _contentPanel.Controls.Add(grid);

            btnEdit.Click += (s, e) =>
            {
                if (grid.SelectedRows.Count > 0)
                {
                    var row = grid.SelectedRows[0];
                    var product = new ProductDto
                    {
                        Id = Guid.Parse(row.Cells["Id"].Value?.ToString() ?? ""),
                        CustomerId = Guid.Parse(row.Cells["CustomerId"].Value?.ToString() ?? ""),
                        Name = row.Cells["Name"].Value?.ToString() ?? "",
                        GTIN = row.Cells["GTIN"].Value?.ToString() ?? "",
                        CustomerName = row.Cells["CustomerName"].Value?.ToString() ?? ""
                    };
                    var form = new NewProductForm(_apiClient, product);
                    if (form.ShowDialog() == DialogResult.OK)
                    {
                        _ = ShowProductsAsync();
                    }
                }
            };

            btnDelete.Click += async (s, e) =>
            {
                if (grid.SelectedRows.Count > 0)
                {
                    var id = Guid.Parse(grid.SelectedRows[0].Cells["Id"].Value?.ToString() ?? "");
                    var productName = grid.SelectedRows[0].Cells["Name"].Value?.ToString();

                    var result = MessageBox.Show(
                        $"Are you sure you want to delete product \"{productName}\"?",
                        "Confirm Delete",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);

                    if (result == DialogResult.Yes)
                    {
                        try
                        {
                            await _apiClient.DeleteProductAsync(id);
                            await ShowProductsAsync();
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show($"Delete error: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                    }
                }
            };

            SetStatus($"{products.Count} products listed");
        }
        catch (Exception ex)
        {
            ShowError("Failed to load products", ex.Message);
        }
    }

    private async Task ShowWorkOrdersAsync()
    {
        ClearContent();
        SetStatus("Loading work orders...");

        try
        {
            var workOrders = await _apiClient.GetWorkOrdersAsync();

            var titleLabel = new Label
            {
                Text = "Work Orders",
                Font = new Font("Segoe UI", 18, FontStyle.Bold),
                Location = new Point(20, 20),
                AutoSize = true
            };
            _contentPanel.Controls.Add(titleLabel);

            var btnNewWorkOrder = new Button
            {
                Text = "+ New Work Order",
                Location = new Point(_contentPanel.Width - 170, 20),
                Size = new Size(130, 35),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = Color.FromArgb(0, 122, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnNewWorkOrder.Click += (s, e) => ShowNewWorkOrderForm();
            _contentPanel.Controls.Add(btnNewWorkOrder);

            var btnDeleteWorkOrder = new Button
            {
                Text = "Delete",
                Location = new Point(_contentPanel.Width - 310, 20),
                Size = new Size(100, 35),
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = Color.FromArgb(220, 53, 69),
                ForeColor = Color.White
            };
            _contentPanel.Controls.Add(btnDeleteWorkOrder);

            var grid = new DataGridView
            {
                Location = new Point(20, 70),
                Size = new Size(_contentPanel.Width - 60, _contentPanel.Height - 150),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None
            };

            grid.Columns.Add("Id", "ID");
            grid.Columns["Id"]!.Visible = false;
            grid.Columns.Add("ProductName", "Product");
            grid.Columns.Add("LotNumber", "Lot Number");
            grid.Columns.Add("Quantity", "Quantity");
            grid.Columns.Add("ExpiryDate", "Expiry Date");
            grid.Columns.Add("Status", "Status");

            string[] statuses = { "Created", "In Progress", "Completed", "Cancelled" };

            foreach (var w in workOrders)
            {
                var statusInt = (int)w.Status;
                var status = statusInt >= 0 && statusInt < statuses.Length ? statuses[statusInt] : "?";
                grid.Rows.Add(w.Id, w.ProductName, w.LotNumber, w.Quantity, w.ExpiryDate.ToString("dd.MM.yyyy"), status);
            }

            _contentPanel.Controls.Add(grid);

            var btnDetail = new Button
            {
                Text = "View Details",
                Location = new Point(20, _contentPanel.Height - 60),
                Size = new Size(150, 40),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left
            };
            btnDetail.Click += async (s, e) =>
            {
                if (grid.SelectedRows.Count > 0)
                {
                    var id = Guid.Parse(grid.SelectedRows[0].Cells["Id"].Value?.ToString() ?? "");
                    await ShowWorkOrderDetailAsync(id);
                }
            };
            _contentPanel.Controls.Add(btnDetail);

            var btnAggregate = new Button
            {
                Text = "Run Aggregation",
                Location = new Point(180, _contentPanel.Height - 60),
                Size = new Size(150, 40),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
                BackColor = Color.FromArgb(0, 122, 204),
                ForeColor = Color.White
            };
            btnAggregate.Click += async (s, e) =>
            {
                if (grid.SelectedRows.Count > 0)
                {
                    var id = Guid.Parse(grid.SelectedRows[0].Cells["Id"].Value?.ToString() ?? "");
                    await AggregateWorkOrderAsync(id);
                }
            };
            _contentPanel.Controls.Add(btnAggregate);

            btnDeleteWorkOrder.Click += async (s, e) =>
            {
                if (grid.SelectedRows.Count > 0)
                {
                    var id = Guid.Parse(grid.SelectedRows[0].Cells["Id"].Value?.ToString() ?? "");
                    var lotNumber = grid.SelectedRows[0].Cells["LotNumber"].Value?.ToString();

                    var result = MessageBox.Show(
                        $"Are you sure you want to delete work order \"{lotNumber}\"?\n\nThis will also delete all serial numbers and packing units!",
                        "Confirm Delete",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Warning);

                    if (result == DialogResult.Yes)
                    {
                        try
                        {
                            await _apiClient.DeleteWorkOrderAsync(id);
                            await ShowWorkOrdersAsync();
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show($"Delete error: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        }
                    }
                }
            };

            SetStatus($"{workOrders.Count} work orders listed");
        }
        catch (Exception ex)
        {
            ShowError("Failed to load work orders", ex.Message);
        }
    }

    private async Task ShowWorkOrderDetailAsync(Guid id)
    {
        ClearContent();
        SetStatus("Loading work order details...");

        try
        {
            var detail = await _apiClient.GetWorkOrderDetailAsync(id);
            if (detail == null)
            {
                ShowError("Error", "Work order not found");
                return;
            }

            // Get production status statistics
            var productionStatus = await _apiClient.GetProductionStatusAsync(id);

            var titleLabel = new Label
            {
                Text = $"Work Order Details - {detail.LotNumber}",
                Font = new Font("Segoe UI", 18, FontStyle.Bold),
                Location = new Point(20, 20),
                AutoSize = true
            };
            _contentPanel.Controls.Add(titleLabel);

            // Basic info panel
            var infoPanel = new Panel
            {
                Location = new Point(20, 70),
                Size = new Size(_contentPanel.Width - 60, 80),
                BackColor = Color.FromArgb(240, 240, 240)
            };

            var info = $"Product: {detail.Product.Name} | GTIN: {detail.Product.GTIN}\n" +
                       $"Customer: {detail.Customer.CompanyName} | GLN: {detail.Customer.GLN}\n" +
                       $"Quantity: {detail.Quantity} | Lot: {detail.LotNumber} | Expiry: {detail.ExpiryDate:dd.MM.yyyy}";

            var infoLabel = new Label
            {
                Text = info,
                Location = new Point(10, 10),
                AutoSize = true,
                Font = new Font("Segoe UI", 10)
            };
            infoPanel.Controls.Add(infoLabel);
            _contentPanel.Controls.Add(infoPanel);

            // Production status statistics panel
            var statsPanel = new Panel
            {
                Location = new Point(20, 160),
                Size = new Size(_contentPanel.Width - 60, 60),
                BackColor = Color.FromArgb(230, 245, 255)
            };

            var statsLabel = new Label
            {
                Text = $"Generated: {productionStatus?.Generated ?? 0} | " +
                       $"Printed: {productionStatus?.Printed ?? 0} | " +
                       $"Verified: {productionStatus?.Verified ?? 0} | " +
                       $"Rejected: {productionStatus?.Rejected ?? 0} | " +
                       $"Aggregated: {productionStatus?.Aggregated ?? 0}",
                Location = new Point(10, 10),
                AutoSize = true,
                Font = new Font("Segoe UI", 11, FontStyle.Bold)
            };
            statsPanel.Controls.Add(statsLabel);

            var runningLabel = new Label
            {
                Text = productionStatus?.IsRunning == true ? "Production Running" : "Production Stopped",
                Location = new Point(10, 35),
                AutoSize = true,
                Font = new Font("Segoe UI", 9),
                ForeColor = productionStatus?.IsRunning == true ? Color.Green : Color.Gray
            };
            statsPanel.Controls.Add(runningLabel);

            _contentPanel.Controls.Add(statsPanel);

            // Action buttons panel
            var actionPanel = new Panel
            {
                Location = new Point(20, 230),
                Size = new Size(_contentPanel.Width - 60, 50),
                BackColor = Color.White
            };

            var btnPrint = new Button
            {
                Text = "Print",
                Location = new Point(0, 5),
                Size = new Size(100, 40),
                BackColor = Color.FromArgb(40, 167, 69),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnPrint.Click += async (s, e) => await PrintSerialsAsync(id);
            actionPanel.Controls.Add(btnPrint);

            var btnVerify = new Button
            {
                Text = "Verify",
                Location = new Point(110, 5),
                Size = new Size(100, 40),
                BackColor = Color.FromArgb(23, 162, 184),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnVerify.Click += async (s, e) => await VerifySerialsAsync(id);
            actionPanel.Controls.Add(btnVerify);

            var btnAggregate = new Button
            {
                Text = "Aggregation",
                Location = new Point(220, 5),
                Size = new Size(100, 40),
                BackColor = Color.FromArgb(0, 122, 204),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnAggregate.Click += async (s, e) =>
            {
                await AggregateWorkOrderAsync(id);
                await ShowWorkOrderDetailAsync(id);
            };
            actionPanel.Controls.Add(btnAggregate);

            var btnRefresh = new Button
            {
                Text = "Refresh",
                Location = new Point(330, 5),
                Size = new Size(80, 40),
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnRefresh.Click += async (s, e) => await ShowWorkOrderDetailAsync(id);
            actionPanel.Controls.Add(btnRefresh);

            var btnReset = new Button
            {
                Text = "Reset",
                Location = new Point(420, 5),
                Size = new Size(100, 40),
                BackColor = Color.FromArgb(255, 193, 7),
                ForeColor = Color.Black,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            btnReset.Click += async (s, e) =>
            {
                var result = MessageBox.Show(
                    "Are you sure you want to reset this work order?\n\n" +
                    "This will:\n" +
                    "• Set all serials back to 'Generated'\n" +
                    "• Delete all boxes and pallets\n" +
                    "• Set the work order status to 'Created'",
                    "Confirm Reset",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);

                if (result == DialogResult.Yes)
                {
                    await ResetWorkOrderAsync(id);
                }
            };
            actionPanel.Controls.Add(btnReset);

            _contentPanel.Controls.Add(actionPanel);

            // Serial Numbers Grid
            var serialLabel = new Label
            {
                Text = "Serial Numbers",
                Font = new Font("Segoe UI", 12, FontStyle.Bold),
                Location = new Point(20, 290),
                AutoSize = true
            };
            _contentPanel.Controls.Add(serialLabel);

            var serialGrid = new DataGridView
            {
                Location = new Point(20, 320),
                Size = new Size(_contentPanel.Width - 60, _contentPanel.Height - 400),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect
            };

            serialGrid.Columns.Add("Id", "ID");
            serialGrid.Columns["Id"]!.Visible = false;
            serialGrid.Columns.Add("Serial", "Serial Number");
            serialGrid.Columns.Add("GS1Barcode", "GS1 Barcode");
            serialGrid.Columns.Add("Status", "Status");

            string[] statuses = { "Generated", "Printed", "Verified", "Rejected", "Aggregated" };

            foreach (var s in detail.SerialNumbers.Take(100))
            {
                var statusInt = (int)s.Status;
                var status = statusInt >= 0 && statusInt < statuses.Length ? statuses[statusInt] : "?";
                serialGrid.Rows.Add(s.Id, s.Serial, s.GS1Barcode, status);
            }

            // Set status colors
            foreach (DataGridViewRow row in serialGrid.Rows)
            {
                var status = row.Cells["Status"].Value?.ToString();
                row.DefaultCellStyle.BackColor = status switch
                {
                    "Generated" => Color.FromArgb(255, 255, 230),
                    "Printed" => Color.FromArgb(230, 255, 230),
                    "Verified" => Color.FromArgb(230, 255, 255),
                    "Rejected" => Color.FromArgb(255, 230, 230),
                    "Aggregated" => Color.FromArgb(240, 240, 255),
                    _ => Color.White
                };
            }

            _contentPanel.Controls.Add(serialGrid);

            // Re-verify button for rejected serials
            var btnRetryVerify = new Button
            {
                Text = "Re-verify Selected Serial",
                Location = new Point(20, _contentPanel.Height - 60),
                Size = new Size(200, 35),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left,
                BackColor = Color.FromArgb(255, 193, 7),
                ForeColor = Color.Black
            };
            btnRetryVerify.Click += async (s, e) =>
            {
                if (serialGrid.SelectedRows.Count > 0)
                {
                    var serialId = Guid.Parse(serialGrid.SelectedRows[0].Cells["Id"].Value?.ToString() ?? "");
                    var status = serialGrid.SelectedRows[0].Cells["Status"].Value?.ToString();
                    if (status != "Rejected")
                    {
                        MessageBox.Show("Only rejected serials can be re-verified.", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    await RetryVerifySingleAsync(serialId, id);
                }
            };
            _contentPanel.Controls.Add(btnRetryVerify);

            var btnBack = new Button
            {
                Text = "< Back",
                Location = new Point(_contentPanel.Width - 120, _contentPanel.Height - 60),
                Size = new Size(100, 35),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Right
            };
            btnBack.Click += async (s, e) => await ShowWorkOrdersAsync();
            _contentPanel.Controls.Add(btnBack);

            SetStatus($"Work order details: {detail.TotalSerials} serial numbers");
        }
        catch (Exception ex)
        {
            ShowError("Failed to load details", ex.Message);
        }
    }

    private async Task PrintSerialsAsync(Guid workOrderId)
    {
        SetStatus("Printing serials...");

        try
        {
            var result = await _apiClient.PrintSerialsAsync(workOrderId);
            MessageBox.Show(
                $"Printing complete!\n\n" +
                $"Total: {result?.Total}\n" +
                $"Succeeded: {result?.Printed}\n" +
                $"Failed: {result?.Failed}",
                "Print Result",
                MessageBoxButtons.OK,
                result?.Failed > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);

            await ShowWorkOrderDetailAsync(workOrderId);
        }
        catch (Exception ex)
        {
            ShowError("Printing failed", ex.Message);
        }
    }

    private async Task VerifySerialsAsync(Guid workOrderId)
    {
        SetStatus("Verifying serials...");

        try
        {
            var result = await _apiClient.VerifySerialsAsync(workOrderId);
            MessageBox.Show(
                $"Verification complete!\n\n" +
                $"Total: {result?.Total}\n" +
                $"Verified: {result?.Verified}\n" +
                $"Rejected: {result?.Rejected}",
                "Verification Result",
                MessageBoxButtons.OK,
                result?.Rejected > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);

            await ShowWorkOrderDetailAsync(workOrderId);
        }
        catch (Exception ex)
        {
            ShowError("Verification failed", ex.Message);
        }
    }

    private async Task RetryVerifySingleAsync(Guid serialId, Guid workOrderId)
    {
        SetStatus("Re-verifying serial...");

        try
        {
            var result = await _apiClient.RetryVerifyAsync(serialId);
            MessageBox.Show(
                result?.Success == true
                    ? "Serial number verified successfully!"
                    : $"Verification failed: {result?.Message}",
                "Re-verification",
                MessageBoxButtons.OK,
                result?.Success == true ? MessageBoxIcon.Information : MessageBoxIcon.Warning);

            await ShowWorkOrderDetailAsync(workOrderId);
        }
        catch (Exception ex)
        {
            ShowError("Re-verification failed", ex.Message);
        }
    }

    private async Task AggregateWorkOrderAsync(Guid id)
    {
        SetStatus("Running aggregation...");

        try
        {
            var result = await _apiClient.AggregateWorkOrderAsync(id);
            MessageBox.Show(
                $"Aggregation complete!\n\n" +
                $"Total Serials: {result?.TotalSerials}\n" +
                $"Boxes Created: {result?.TotalBoxes}\n" +
                $"Pallets Created: {result?.TotalPallets}",
                "Success",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            await ShowWorkOrdersAsync();
        }
        catch (Exception ex)
        {
            ShowError("Aggregation failed", ex.Message);
        }
    }

    private async Task ResetWorkOrderAsync(Guid id)
    {
        SetStatus("Resetting work order...");

        try
        {
            await _apiClient.ResetWorkOrderAsync(id);
            MessageBox.Show(
                "Work order reset successfully!\n\n" +
                "• All serials set back to 'Generated'\n" +
                "• Boxes and pallets deleted\n" +
                "• Work order status set to 'Created'",
                "Reset Successful",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            await ShowWorkOrderDetailAsync(id);
        }
        catch (Exception ex)
        {
            ShowError("Reset failed", ex.Message);
        }
    }

    private void ShowNewWorkOrderForm()
    {
        var form = new NewWorkOrderForm(_apiClient);
        if (form.ShowDialog() == DialogResult.OK)
        {
            _ = ShowWorkOrdersAsync();
        }
    }

    private void ShowNewCustomerForm()
    {
        var form = new NewCustomerForm(_apiClient);
        if (form.ShowDialog() == DialogResult.OK)
        {
            _ = ShowCustomersAsync();
        }
    }

    private void ShowNewProductForm()
    {
        var form = new NewProductForm(_apiClient);
        if (form.ShowDialog() == DialogResult.OK)
        {
            _ = ShowProductsAsync();
        }
    }

    private void ShowError(string title, string message)
    {
        SetStatus($"Error: {message}");
        MessageBox.Show(message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
