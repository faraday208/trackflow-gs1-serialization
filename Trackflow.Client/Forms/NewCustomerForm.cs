using Trackflow.Client.Services;
using Trackflow.Shared.DTOs;

namespace Trackflow.Client.Forms;

public class NewCustomerForm : Form
{
    private readonly ApiClient _apiClient;
    private readonly TextBox _txtCompanyName;
    private readonly TextBox _txtGLN;
    private readonly TextBox _txtDescription;

    public bool IsEditMode { get; }
    public Guid? CustomerId { get; }

    public NewCustomerForm(ApiClient apiClient, CustomerDto? existing = null)
    {
        _apiClient = apiClient;
        IsEditMode = existing != null;
        CustomerId = existing?.Id;

        Text = IsEditMode ? "Edit Customer" : "New Customer";
        Size = new Size(400, 280);
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;

        var lblCompanyName = new Label
        {
            Text = "Company Name:",
            Location = new Point(20, 20),
            AutoSize = true
        };
        Controls.Add(lblCompanyName);

        _txtCompanyName = new TextBox
        {
            Location = new Point(20, 45),
            Size = new Size(340, 25),
            Text = existing?.CompanyName ?? ""
        };
        Controls.Add(_txtCompanyName);

        var lblGLN = new Label
        {
            Text = "GLN (13 digits):",
            Location = new Point(20, 80),
            AutoSize = true
        };
        Controls.Add(lblGLN);

        _txtGLN = new TextBox
        {
            Location = new Point(20, 105),
            Size = new Size(230, 25),
            MaxLength = 13,
            Text = existing?.GLN ?? ""
        };
        Controls.Add(_txtGLN);

        var btnAutoGenerate = new Button
        {
            Text = "Auto Generate",
            Location = new Point(260, 103),
            Size = new Size(100, 27)
        };
        btnAutoGenerate.Click += async (s, e) => await GenerateGLNAsync();
        Controls.Add(btnAutoGenerate);

        var lblDescription = new Label
        {
            Text = "Description:",
            Location = new Point(20, 140),
            AutoSize = true
        };
        Controls.Add(lblDescription);

        _txtDescription = new TextBox
        {
            Location = new Point(20, 165),
            Size = new Size(340, 25),
            Text = existing?.Description ?? ""
        };
        Controls.Add(_txtDescription);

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
    }

    private async Task GenerateGLNAsync()
    {
        try
        {
            var gln = await _apiClient.GenerateGLNAsync();
            _txtGLN.Text = gln;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"GLN generation error: {ex.Message}", "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(_txtCompanyName.Text))
        {
            MessageBox.Show("Company name is required.", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(_txtGLN.Text) || _txtGLN.Text.Length != 13)
        {
            MessageBox.Show("GLN must be 13 digits.", "Warning", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            var dto = new CreateCustomerDto
            {
                CompanyName = _txtCompanyName.Text.Trim(),
                GLN = _txtGLN.Text.Trim(),
                Description = string.IsNullOrWhiteSpace(_txtDescription.Text) ? null : _txtDescription.Text.Trim()
            };

            if (IsEditMode && CustomerId.HasValue)
            {
                await _apiClient.UpdateCustomerAsync(CustomerId.Value, dto);
            }
            else
            {
                await _apiClient.CreateCustomerAsync(dto);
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
