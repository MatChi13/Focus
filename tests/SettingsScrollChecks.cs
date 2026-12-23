using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Focus
{
    internal static partial class Tests
    {
        static void TestSettingsScroll()
        {
            var dialog=new Preferences(null,new Options { Mode=Mode.Gemini },false,o=>false).Dialog;
            var root=(FrameworkElement)dialog.Content;
            var scroll=dialog.Item<ScrollViewer>("SettingsScroll");
            var title=dialog.Item<TextBlock>("Head");
            var save=dialog.Item<Button>("Accept");
            var guide=dialog.Item<Border>("KeyGuidePanel");
            dialog.Item<Button>("KeyHelp").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            root.Measure(new Size(492,680));
            root.Arrange(new Rect(0,0,492,680));
            root.UpdateLayout();
            var bar=(ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar",scroll);
            var track=(Track)bar.Template.FindName("PART_Track",bar);
            var handle=(Border)track.Thumb.Template.FindName("Handle",track.Thumb);
            Verify(bar.Visibility==Visibility.Visible && handle.ActualWidth<=7 && handle.ActualWidth>0 &&
                track.Thumb.ActualWidth>=14 && track.Thumb.ActualHeight>0 && track.Thumb.ActualHeight<bar.ActualHeight &&
                bar.TranslatePoint(new Point(),root).X>=guide.TranslatePoint(new Point(guide.ActualWidth,0),root).X,
                "settings scrollbar has a slim handle, a wider hit area and a separate gutter");
            var titleAt=title.TranslatePoint(new Point(),root);
            var saveAt=save.TranslatePoint(new Point(),root);
            ScrollBar.PageDownCommand.Execute(null,track.IncreaseRepeatButton);
            root.UpdateLayout();
            Verify(scroll.VerticalOffset>0 && Math.Abs(scroll.VerticalOffset-bar.Value)<1 &&
                track.Thumb.TranslatePoint(new Point(),track).Y>0 && titleAt==title.TranslatePoint(new Point(),root) &&
                saveAt==save.TranslatePoint(new Point(),root),"paging moves the thumb and keeps settings actions visible");
            Verify(dialog.FindName("SpeedPanel")==null && dialog.FindName("SpeedTest")==null &&
                dialog.FindName("TestList")==null && dialog.FindName("TestDetails")==null,
                "settings omit quiz selection, requests and reports");
            dialog.Item<RadioButton>("Local").IsChecked=true;
            root.UpdateLayout();
            Verify(bar.Visibility==Visibility.Collapsed && scroll.VerticalOffset==0,
                "short settings hide the scrollbar and clear its offset");
            dialog.Close();
        }
    }
}
