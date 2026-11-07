namespace DatExplorerIII.Views
{
	using System;
	using System.Windows;
	using ViewModels;

	/// <summary>
	/// The pictures of a folder as small pictures side by side; a double click on one opens it in the viewer.
	/// </summary>
	public partial class ContactSheetWindow : Window
	{
		public ContactSheetWindow(ContactSheetViewModel sheet)
		{
			DataContext = sheet;
			InitializeComponent();
			TitleBarTheme.Attach(this);

			// The pictures that were not read yet are not read once the window is gone.
			Closed += (_, _) => sheet.Dispose();
		}
	}
}
