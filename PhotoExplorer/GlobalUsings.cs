global using System.IO;
// プロジェクトの名前空間 PhotoExplorer.Application と System.Windows.Application の衝突を避ける
global using WpfApplication = System.Windows.Application;
// ViewModel は macOS 版（PhotoExplorer.Mac）と共有するので、OS で違う型はここの別名で切り替える
global using Clipboard = System.Windows.Clipboard;
global using CollectionViewSource = System.Windows.Data.CollectionViewSource;
global using CommandManager = System.Windows.Input.CommandManager;
global using DispatcherPriority = System.Windows.Threading.DispatcherPriority;
global using DispatcherTimer = System.Windows.Threading.DispatcherTimer;
global using ICollectionView = System.ComponentModel.ICollectionView;
global using ImageSource = System.Windows.Media.ImageSource;
global using TaskbarItemProgressState = System.Windows.Shell.TaskbarItemProgressState;
