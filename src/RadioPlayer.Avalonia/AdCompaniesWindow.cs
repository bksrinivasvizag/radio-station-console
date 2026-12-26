using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RadioPlayer.Controls;
using RadioPlayer.Core.Models;
using RadioPlayer.Core.Services;

namespace RadioPlayer;

/// <summary>The companies: advertisers, agencies and media shops, with how to reach them. A new name here is the new name in their ads too.</summary>
public sealed class AdCompaniesWindow
{
    private sealed class Item
    {
        public string OldName = "";
        public AdCompany Company = new();
        public int Ads;
        public override string ToString() => (Company.Name.Trim().Length > 0 ? Company.Name.Trim() : "(new company)") + (Ads > 0 ? $"   ·  {AdViews.Count(Ads)}" : "");
    }

    private readonly AdService _ads;
    private readonly List<Item> _items;
    private readonly ListBox _list = new() { BorderThickness = new Thickness(1) };
    private readonly TextBox _find = AdUi.Tip(AdUi.Box(""), "Type a part of a name to find it"), _name = AdUi.Box(""), _contact = AdUi.Box(""), _phone = AdUi.Box(""), _email = AdUi.Box(""), _tax = AdUi.Box("");
    private readonly TextBox _address = AdUi.Lines("", 50), _notes = AdUi.Lines("", 50);
    private readonly StackPanel _form = new();
    private List<Item> _shown = new();
    private Item? _on;
    private bool _filling;

    public Window Window { get; }

    public AdCompaniesWindow(Window owner, AdService ads)
    {
        _ads = ads;
        int Used(string name) => ads.Ads.Count(a => new[] { a.Advertiser, a.Agency, a.MediaShop }.Any(x => string.Equals(x.Trim(), name.Trim(), StringComparison.CurrentCultureIgnoreCase)));
        _items = ads.Data.Companies.Select(c => new Item { OldName = c.Name, Ads = Used(c.Name),
            Company = new AdCompany { Name = c.Name, Contact = c.Contact, Phone = c.Phone, Email = c.Email, Address = c.Address, TaxNo = c.TaxNo, Notes = c.Notes } })
            .OrderBy(i => i.Company.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        var left = new DockPanel { Width = 270, Margin = new Thickness(0, 0, 16, 0) };
        var find = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var word = AdUi.Word("Find", 0);
        DockPanel.SetDock(word, Dock.Left);
        find.Children.Add(word);
        find.Children.Add(_find);
        DockPanel.SetDock(find, Dock.Top);
        left.Children.Add(find);
        var under = AdUi.Line(AdUi.Small("New company", "Its name and how to reach it", Add, "plus"), AdUi.Small("Delete", "Takes the company out of this list", Delete, "trash"));
        under.Margin = new Thickness(0, 8, 0, 0);
        DockPanel.SetDock(under, Dock.Bottom);
        left.Children.Add(under);
        left.Children.Add(_list);

        foreach (var (label, box) in new (string, Control)[] { ("Name", _name), ("Contact person", _contact), ("Phone", _phone), ("E-mail", _email), ("Tax no.", _tax), ("Address", _address), ("Notes", _notes) })
            _form.Children.Add(Ui.Row(label, box, 120));

        var save = Ui.Button("Save", (_, _) => Save(), primary: true, minWidth: 90);
        save.Margin = new Thickness(0);
        var bar = AdUi.Line(Ui.Button("Cancel", (_, _) => Window!.Close(), minWidth: 80), save);
        bar.HorizontalAlignment = HorizontalAlignment.Right;
        bar.Margin = new Thickness(0, 12, 0, 0);

        var root = new DockPanel { Margin = new Thickness(16, 12, 16, 14) };
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        DockPanel.SetDock(left, Dock.Left);
        root.Children.Add(left);
        root.Children.Add(new ScrollViewer { Content = _form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 28, 0, 0) });

        _find.TextChanged += (_, _) => Fill(_on);
        _list.SelectionChanged += (_, _) => { if (!_filling) Open(_list.SelectedIndex >= 0 && _list.SelectedIndex < _shown.Count ? _shown[_list.SelectedIndex] : null); };
        _name.TextChanged += (_, _) =>
        {
            if (_filling || _on == null) return;
            _on.Company.Name = _name.Text ?? "";
            int i = _shown.IndexOf(_on);
            if (i < 0) return;
            _filling = true;
            _list.Items[i] = _on.ToString();
            _list.SelectedIndex = i;
            _filling = false;
        };
        Fill(_items.FirstOrDefault());
        Window = AdUi.Win(owner, "Companies", 760, 500, root, WindowHelp.AdCompanies);
        Window.MinWidth = 600;
        Window.MinHeight = 380;
    }

    private void Keep()
    {
        if (_on == null) return;
        var c = _on.Company;
        (c.Name, c.Contact, c.Phone, c.Email, c.TaxNo, c.Address, c.Notes) = ((_name.Text ?? "").Trim(), (_contact.Text ?? "").Trim(), (_phone.Text ?? "").Trim(), (_email.Text ?? "").Trim(), (_tax.Text ?? "").Trim(), (_address.Text ?? "").Trim(), (_notes.Text ?? "").Trim());
    }

    private void Fill(Item? choose)
    {
        Keep();
        string q = (_find.Text ?? "").Trim();
        _shown = _items.Where(i => q.Length == 0 || $"{i.Company.Name} {i.Company.Contact} {i.Company.Phone}".Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        _filling = true;
        _list.Items.Clear();
        foreach (var i in _shown) _list.Items.Add(i.ToString());
        _list.SelectedIndex = choose != null ? _shown.IndexOf(choose) : -1;
        _filling = false;
        Open(_list.SelectedIndex >= 0 ? choose : null);
    }

    private void Open(Item? item)
    {
        if (_on != item) Keep();
        _on = item;
        _filling = true;
        var c = item?.Company ?? new AdCompany();
        (_name.Text, _contact.Text, _phone.Text, _email.Text, _tax.Text, _address.Text, _notes.Text) = (c.Name, c.Contact, c.Phone, c.Email, c.TaxNo, c.Address, c.Notes);
        _form.IsEnabled = item != null;
        _filling = false;
    }

    private void Add()
    {
        var item = new Item();
        _items.Insert(0, item);
        _find.Text = "";
        Fill(item);
        _name.Focus();
    }

    private void Delete()
    {
        if (_on is not { } item) return;
        if (item.Ads > 0 && !Ui.Confirm(Window, $"Take “{item.Company.Name.Trim()}” out of this list?\n\n{AdViews.Count(item.Ads)} of this company stay as they are, with its name.")) return;
        int at = _shown.IndexOf(item);
        _items.Remove(item);
        _on = null;
        Fill(_shown.Where(i => i != item).ElementAtOrDefault(Math.Max(0, at - 1)));
    }

    private void Save()
    {
        Keep();
        var twice = _items.Where(i => i.Company.Name.Length > 0).GroupBy(i => i.Company.Name, StringComparer.CurrentCultureIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (twice != null) { Ui.Info(Window, $"“{twice.Key}” is in the list twice. Give one of them another name, or delete it."); return; }
        _ads.SaveCompanies(_items.OrderBy(i => i.Company.Name, StringComparer.CurrentCultureIgnoreCase).Select(i => (i.OldName, i.Company)));
        Window.Close();
    }
}
