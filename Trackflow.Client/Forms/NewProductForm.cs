using Trackflow.Client.Services;
using Trackflow.Shared.DTOs;

namespace Trackflow.Client.Forms;

public class NewProductForm : Form
{
    private readonly ApiClient _apiClient;
    private readonly ComboBox _cmbCustomer;
    private readonly TextBox _txtName;
    private readonly TextBox _txtGTIN;
    private List<CustomerDto> _customers = new();

    private readonly ProductDto? _existingProduct;
    public bool IsEditMode => _existingProduct != null;
    public Guid? ProductId => _existingProduct?.Id;

    public NewProductForm(ApiClient apiClient, ProductDto? existing = null)
    {
        _apiClient = apiClient;
        _existingProduct = existing;

        Text = existing == null ? "New Product" : "Edit Product";
        Size = new Size(400, 280);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;

        var lblCustomer = new Label
        {
            Text = "Customer:",
            Location = new Point(20, 20),
            AutoSize = true
        };
        Controls.Add(lblCustomer);

        _cmbCustomer = new ComboBox
        {
            Location = new Point(20, 45),
            Size = new Size(340, 25),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        Controls.Add(_cmbCustomer);

        var lblName = new Label
        {
            Text = "Product Name:",
            Location = new Point(20, 80),
            AutoSize = true
        };
        Controls.Add(lblName);

        _txtName = new TextBox
        {
            Location = new Point(20, 105),
            Size = new Size(340, 25)
        };
        Controls.Add(_txtName);

        var lblGTIN = new Label
        {
            Text = "GTIN (14 digits):",
            Location = new Point(20, 140),
            AutoSize = true
        };
        Controls.Add(lblGTIN);

        _txtGTIN = new TextBox
        {
            Location = new Point(20, 165),
            Size = new Size(340, 25),
            MaxLength = 14
        };
        Controls.Add(_txtGTIN);

        var btnSave = new Button
        {
            Text = "Save",
            Location = new Point(170, 205),
            Size = new Size(90, 30),
            BackColor = Color.FromArgb(0, 122, 204),
            ForeColor = Color.White
        };
        btnSave.Click += async (s, e) => await SaveAsync();
        Controls.Add(btnSave);

        var btnCancel = new Button
        {
            Text = "Cancel",
            Location = new Point(270, 205),
            Size = new Size(90, 30)
        };
        btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(btnCancel);

        Load += async (s, e) => await LoadCustomersAsync();
    }

    private async Task LoadCustomersAsync()
    {
        try
        {
            _customers = await _apiClient.GetCustomersAsync();
            _cmbCustomer.Items.Clear();
            foreach (var c in _customers)
            {
                _cmbCustomer.Items.Add(c.CompanyName);
            }

            if (_existingProduct != null)
            {
                _txtName.Text = _existingProduct.Name;
                _txtGTIN.Text = _existingProduct.GTIN;

                var customerIndex = _customers.FindIndex(c => c.Id == _existingProduct.CustomerId);
                if (customerIndex >= 0)
                    _cmbCustomer.SelectedIndex = customerIndex;
            }
            else if (_cmbCustomer.Items.Count > 0)
            {
                _cmbCustomer.SelectedIndex = 0;
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to load customers: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task SaveAsync()
    {
        if (_cmbCustomer.SelectedIndex < 0)
        {
            MessageBox.Show("Please select a customer.", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(_txtName.Text))
        {
            MessageBox.Show("Product name is required.", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(_txtGTIN.Text) || _txtGTIN.Text.Length != 14)
        {
            MessageBox.Show("GTIN must be 14 digits.", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            var selectedCustomer = _customers[_cmbCustomer.SelectedIndex];

            var dto = new CreateProductDto
            {
                CustomerId = selectedCustomer.Id,
                Name = _txtName.Text.Trim(),
                GTIN = _txtGTIN.Text.Trim()
            };

            if (IsEditMode)
            {
                await _apiClient.UpdateProductAsync(_existingProduct!.Id, dto);
            }
            else
            {
                await _apiClient.CreateProductAsync(dto);
            }

            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Save error: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
