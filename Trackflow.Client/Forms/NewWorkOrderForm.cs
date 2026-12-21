using Trackflow.Client.Services;
using Trackflow.Shared.DTOs;

namespace Trackflow.Client.Forms;

public class NewWorkOrderForm : Form
{
    private readonly ApiClient _apiClient;
    private readonly ComboBox _productCombo;
    private readonly NumericUpDown _quantityInput;
    private readonly TextBox _lotNumberInput;
    private readonly DateTimePicker _expiryPicker;
    private readonly NumericUpDown _serialStartInput;
    private readonly NumericUpDown _boxCapacityInput;
    private readonly NumericUpDown _palletCapacityInput;

    public NewWorkOrderForm(ApiClient apiClient)
    {
        _apiClient = apiClient;

        Text = "Create Work Order";
        Size = new Size(450, 450);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;

        var y = 20;
        var labelWidth = 120;
        var inputX = 140;
        var inputWidth = 270;

        // Product
        AddLabel("Product:", y);
        _productCombo = new ComboBox
        {
            Location = new Point(inputX, y),
            Size = new Size(inputWidth, 25),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        Controls.Add(_productCombo);
        y += 40;

        // Quantity
        AddLabel("Quantity:", y);
        _quantityInput = new NumericUpDown
        {
            Location = new Point(inputX, y),
            Size = new Size(inputWidth, 25),
            Minimum = 1,
            Maximum = 100000,
            Value = 100
        };
        Controls.Add(_quantityInput);
        y += 40;

        // Lot number
        AddLabel("Lot Number:", y);
        _lotNumberInput = new TextBox
        {
            Location = new Point(inputX, y),
            Size = new Size(inputWidth, 25),
            Text = $"LOT{DateTime.Now:yyyyMMdd}"
        };
        Controls.Add(_lotNumberInput);
        y += 40;

        // Expiry date
        AddLabel("Expiry Date:", y);
        _expiryPicker = new DateTimePicker
        {
            Location = new Point(inputX, y),
            Size = new Size(inputWidth, 25),
            Format = DateTimePickerFormat.Short,
            Value = DateTime.Now.AddYears(2)
        };
        Controls.Add(_expiryPicker);
        y += 40;

        // Serial start
        AddLabel("Serial Start:", y);
        _serialStartInput = new NumericUpDown
        {
            Location = new Point(inputX, y),
            Size = new Size(inputWidth, 25),
            Minimum = 1,
            Maximum = 999999999,
            Value = 1
        };
        Controls.Add(_serialStartInput);
        y += 40;

        // Box capacity
        AddLabel("Box Capacity:", y);
        _boxCapacityInput = new NumericUpDown
        {
            Location = new Point(inputX, y),
            Size = new Size(inputWidth, 25),
            Minimum = 1,
            Maximum = 1000,
            Value = 10
        };
        Controls.Add(_boxCapacityInput);
        y += 40;

        // Pallet capacity
        AddLabel("Pallet Capacity:", y);
        _palletCapacityInput = new NumericUpDown
        {
            Location = new Point(inputX, y),
            Size = new Size(inputWidth, 25),
            Minimum = 1,
            Maximum = 100,
            Value = 10
        };
        Controls.Add(_palletCapacityInput);
        y += 50;

        // Buttons
        var btnCreate = new Button
        {
            Text = "Create",
            Location = new Point(inputX, y),
            Size = new Size(100, 35),
            BackColor = Color.FromArgb(0, 122, 204),
            ForeColor = Color.White
        };
        btnCreate.Click += BtnCreate_Click;
        Controls.Add(btnCreate);

        var btnCancel = new Button
        {
            Text = "Cancel",
            Location = new Point(inputX + 110, y),
            Size = new Size(100, 35)
        };
        btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(btnCancel);

        Load += async (s, e) => await LoadProductsAsync();
    }

    private void AddLabel(string text, int y)
    {
        var label = new Label
        {
            Text = text,
            Location = new Point(20, y + 3),
            AutoSize = true,
            Font = new Font("Segoe UI", 10)
        };
        Controls.Add(label);
    }

    private async Task LoadProductsAsync()
    {
        try
        {
            var products = await _apiClient.GetProductsAsync();
            _productCombo.Items.Clear();
            foreach (var p in products)
            {
                _productCombo.Items.Add(new ProductItem(p.Id, $"{p.Name} ({p.GTIN})"));
            }
            if (_productCombo.Items.Count > 0)
                _productCombo.SelectedIndex = 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to load products: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void BtnCreate_Click(object? sender, EventArgs e)
    {
        if (_productCombo.SelectedItem == null)
        {
            MessageBox.Show("Please select a product", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(_lotNumberInput.Text))
        {
            MessageBox.Show("Please enter a lot number", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            var productItem = (ProductItem)_productCombo.SelectedItem;
            var dto = new CreateWorkOrderDto
            {
                ProductId = productItem.Id,
                Quantity = (int)_quantityInput.Value,
                LotNumber = _lotNumberInput.Text,
                ExpiryDate = DateOnly.FromDateTime(_expiryPicker.Value),
                SerialStart = (int)_serialStartInput.Value,
                BoxCapacity = (int)_boxCapacityInput.Value,
                PalletCapacity = (int)_palletCapacityInput.Value
            };

            var result = await _apiClient.CreateWorkOrderAsync(dto);

            MessageBox.Show(
                $"Work order created!\n\n" +
                $"Lot Number: {result?.LotNumber}\n" +
                $"Quantity: {result?.Quantity} serial numbers generated",
                "Success",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);

            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Failed to create work order: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private class ProductItem
    {
        public Guid Id { get; }
        public string DisplayText { get; }

        public ProductItem(Guid id, string displayText)
        {
            Id = id;
            DisplayText = displayText;
        }

        public override string ToString() => DisplayText;
    }
}
