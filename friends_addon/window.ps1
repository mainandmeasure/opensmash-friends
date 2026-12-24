$script:SetupSession = $null

# Pin the helper before asking. The installed script and its file list can both change.
function Get-FirewallHelper($folder) {
    try {
        $bytes = [IO.File]::ReadAllBytes("$folder\firewall.ps1")
        $hash = [Security.Cryptography.SHA256]::Create()
        try { $sum = [BitConverter]::ToString($hash.ComputeHash($bytes)).Replace('-','') }
        finally { $hash.Dispose() }
        if ($sum -ne '8116FC4999D140DA2447389F44B542285A1D70BB15616ADF474B1D625BA84146') { return }
        $source = [Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xfeff)
        [scriptblock]::Create($source)
    } catch { return }
}

$script:SetupWorker = {
    param($session, $title, [string[]]$steps)

    $ErrorActionPreference = 'Stop'
    $script:sw = @{
        Timer = $null
        Prompt = $null
        Confirming = $false
        CloseReplies = [System.Collections.Generic.List[object]]::new()
        AllowClose = $false
        PreviousFocus = $null
        Picking = $false
        DeferredFile = $null
        Rows = [System.Collections.Generic.List[object]]::new()
        Buttons = [System.Collections.Generic.List[object]]::new()
    }

    function Set-SWFade($element, [double]$from, [int]$milliseconds) {
        $a = [System.Windows.Media.Animation.DoubleAnimation]::new()
        $a.From = $from
        $a.To = 1
        $a.Duration = [System.Windows.Duration]::new([TimeSpan]::FromMilliseconds($milliseconds))
        $a.FillBehavior = 'Stop'
        $element.BeginAnimation([System.Windows.UIElement]::OpacityProperty, $a)
    }

    function Set-SWCopy([string]$heading, [string]$detail) {
        $sw.Heading.Text = $heading
        $sw.Detail.Text = $detail
        Set-SWFade $sw.Copy 0.35 160
    }

    function Set-SWRow($message) {
        if ($message.Index -lt 0 -or $message.Index -ge $sw.Rows.Count) { return }
        $row = $sw.Rows[$message.Index]
        if ($message.ContainsKey('State')) {
            $row.Marker.Tag = $message.State
            $status = @{
                doing = 'In progress'
                done = 'Complete'
                failed = 'Failed'
                skipped = 'Skipped'
            }[$message.State]
            [System.Windows.Automation.AutomationProperties]::SetName(
                $row.Label, ($row.Label.Text + ', ' + $status))
        }
        if ($message.ContainsKey('Text')) {
            $row.Detail.Text = $message.Text
            $row.Detail.Visibility = if ($message.Text) { 'Visible' } else { 'Collapsed' }
        }
    }

    function Complete-SWPrompt([int]$choice) {
        $prompt = $sw.Prompt
        if ($null -eq $prompt) { return }
        $sw.Prompt = $null
        $sw.Countdown.Visibility = 'Collapsed'
        $sw.Actions.Children.Clear()
        $sw.Buttons.Clear()
        [void]$prompt.Request.Reply.TrySetResult($choice)
    }

    function Update-SWCountdown {
        $prompt = $sw.Prompt
        if ($null -eq $prompt -or $null -eq $prompt.Clock -or $sw.Confirming) { return }
        $left = $prompt.Request.After - $prompt.Clock.Elapsed.TotalSeconds
        if ($left -le 0) {
            Complete-SWPrompt $prompt.Request.Default
            return
        }
        $seconds = [Math]::Ceiling($left)
        if ($seconds -ne $prompt.LastSecond) {
            $prompt.LastSecond = $seconds
            $sw.Countdown.Text = '{0} in {1} s' -f $prompt.Request.Buttons[$prompt.Request.Default], $seconds
        }
    }

    function Show-SWPrompt($message) {
        Set-SWCopy $message.Text $message.Small
        $sw.Prompt = @{ Request = $message; Clock = $null; LastSecond = -1 }

        for ($i = 0; $i -lt $message.Buttons.Count; $i++) {
            $button = [System.Windows.Controls.Button]::new()
            $button.Content = $message.Buttons[$i]
            $button.Tag = $i
            $button.IsDefault = ($i -eq $message.Default)
            $button.Margin = [System.Windows.Thickness]::new(0, 0, 8, 6)
            [System.Windows.Automation.AutomationProperties]::SetName($button, $message.Buttons[$i])
            $button.Add_Click({
                param($sender, $eventArgs)
                Complete-SWPrompt ([int]$sender.Tag)
            })
            [void]$sw.Actions.Children.Add($button)
            $sw.Buttons.Add($button)
        }

        if (-not $sw.Confirming) { [void]$sw.Buttons[$message.Default].Focus() }
        if ($message.After -ge 0) {
            $sw.Countdown.Text = ''
            $sw.Countdown.Visibility = 'Visible'
            $sw.Prompt.Clock = [System.Diagnostics.Stopwatch]::new()
            if (-not $sw.Confirming) { $sw.Prompt.Clock.Start() }
            Update-SWCountdown
        }
    }

    function Resume-SWWindow {
        $sw.Confirming = $false
        $sw.Confirm.Visibility = 'Collapsed'
        $sw.Keep.IsDefault = $false
        $sw.Main.IsEnabled = $true
        if ($null -ne $sw.Prompt -and $null -ne $sw.Prompt.Clock) {
            $sw.Prompt.Clock.Start()
        }

        $focused = $false
        if ($sw.PreviousFocus -is [System.Windows.UIElement] -and $sw.PreviousFocus.IsVisible) {
            $focused = $sw.PreviousFocus.Focus()
        }
        if (-not $focused -and $null -ne $sw.Prompt) {
            [void]$sw.Buttons[$sw.Prompt.Request.Default].Focus()
        }
        $sw.PreviousFocus = $null
        foreach ($reply in $sw.CloseReplies) { [void]$reply.TrySetResult($false) }
        $sw.CloseReplies.Clear()
    }

    function Open-SWPicker($message) {
        $path = ''
        $sw.Picking = $true
        try {
            $picker = [Microsoft.Win32.OpenFileDialog]::new()
            $picker.Title = $message.Title
            if ($message.Filter) { $picker.Filter = $message.Filter }
            $picker.CheckFileExists = $false
            $picker.ValidateNames = $false
            $picker.RestoreDirectory = $true
            if ($picker.ShowDialog($sw.Window) -eq $true -and [IO.File]::Exists($picker.FileName)) {
                $path = $picker.FileName
            }
        } catch {
            $path = ''
        } finally {
            $sw.Picking = $false
            [void]$message.Reply.TrySetResult($path)
        }
    }

    try {
        Add-Type -AssemblyName WindowsBase, PresentationCore, PresentationFramework

        [xml]$layout = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="760" Height="480" WindowStyle="None" ResizeMode="NoResize"
        AllowsTransparency="True" Background="Transparent" WindowStartupLocation="Manual"
        FontFamily="Segoe UI" Foreground="#F4F4F2" UseLayoutRounding="True"
        SnapsToDevicePixels="True">
  <Window.Resources>
    <SolidColorBrush x:Key="Ink" Color="#F4F4F2"/>
    <SolidColorBrush x:Key="Muted" Color="#B4B4B0"/>
    <SolidColorBrush x:Key="Good" Color="#3DFF8A"/>
    <SolidColorBrush x:Key="Bad" Color="#FF3B30"/>
    <Style TargetType="Button">
      <Setter Property="Background" Value="#151517"/>
      <Setter Property="Foreground" Value="#F4F4F2"/>
      <Setter Property="FontSize" Value="14"/>
      <Setter Property="FontWeight" Value="SemiBold"/>
      <Setter Property="Padding" Value="15,7"/>
      <Setter Property="MinHeight" Value="34"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="Button">
            <Grid>
              <Border Background="{TemplateBinding Background}" CornerRadius="7"/>
              <Border x:Name="Hover" Background="#32FFFFFF" CornerRadius="7" Opacity="0"/>
              <Border x:Name="Press" Background="#67000000" CornerRadius="7" Opacity="0"/>
              <Border x:Name="FocusMark" BorderBrush="#F4F4F2" BorderThickness="1"
                      CornerRadius="5" Margin="2" Visibility="Collapsed"/>
              <ContentPresenter Margin="{TemplateBinding Padding}" HorizontalAlignment="Center"
                                VerticalAlignment="Center" RecognizesAccessKey="False"/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Trigger.EnterActions>
                  <BeginStoryboard><Storyboard>
                    <DoubleAnimation Storyboard.TargetName="Hover" Storyboard.TargetProperty="Opacity"
                                     To="1" Duration="0:0:0.13"/>
                  </Storyboard></BeginStoryboard>
                </Trigger.EnterActions>
                <Trigger.ExitActions>
                  <BeginStoryboard><Storyboard>
                    <DoubleAnimation Storyboard.TargetName="Hover" Storyboard.TargetProperty="Opacity"
                                     To="0" Duration="0:0:0.15"/>
                  </Storyboard></BeginStoryboard>
                </Trigger.ExitActions>
              </Trigger>
              <Trigger Property="IsPressed" Value="True">
                <Trigger.EnterActions>
                  <BeginStoryboard><Storyboard>
                    <DoubleAnimation Storyboard.TargetName="Press" Storyboard.TargetProperty="Opacity"
                                     To="1" Duration="0:0:0.07"/>
                  </Storyboard></BeginStoryboard>
                </Trigger.EnterActions>
                <Trigger.ExitActions>
                  <BeginStoryboard><Storyboard>
                    <DoubleAnimation Storyboard.TargetName="Press" Storyboard.TargetProperty="Opacity"
                                     To="0" Duration="0:0:0.10"/>
                  </Storyboard></BeginStoryboard>
                </Trigger.ExitActions>
              </Trigger>
              <Trigger Property="IsKeyboardFocused" Value="True">
                <Setter TargetName="FocusMark" Property="Visibility" Value="Visible"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
      <Style.Triggers>
        <Trigger Property="IsDefault" Value="True">
          <Setter Property="Background" Value="#FF3B30"/>
          <Setter Property="Foreground" Value="#050505"/>
        </Trigger>
      </Style.Triggers>
    </Style>
    <Style x:Key="StepMarker" TargetType="ContentControl">
      <Setter Property="Width" Value="18"/>
      <Setter Property="Height" Value="18"/>
      <Setter Property="Template">
        <Setter.Value>
          <ControlTemplate TargetType="ContentControl">
            <Grid>
              <Ellipse x:Name="Ring" Margin="2" Stroke="#6D6D70" StrokeThickness="1.5"/>
              <Path x:Name="Arc" Data="M 9,2 A 7,7 0 0 1 16,9" Stroke="#FF3B30"
                    StrokeThickness="2" StrokeEndLineCap="Round" Visibility="Collapsed">
                <Path.RenderTransform><RotateTransform CenterX="9" CenterY="9"/></Path.RenderTransform>
              </Path>
              <Path x:Name="Tick" Data="M 3.5,9 L 7,12.5 L 14.5,5.5" Stroke="#3DFF8A"
                    StrokeThickness="2" StrokeStartLineCap="Round" StrokeEndLineCap="Round"
                    StrokeLineJoin="Round" Visibility="Collapsed"/>
              <Path x:Name="Cross" Data="M 5,5 L 13,13 M 13,5 L 5,13" Stroke="#FF3B30"
                    StrokeThickness="2" Visibility="Collapsed"/>
              <Path x:Name="Dash" Data="M 4,9 L 14,9" Stroke="#FFC21A"
                    StrokeThickness="2" StrokeStartLineCap="Round" StrokeEndLineCap="Round"
                    Visibility="Collapsed"/>
            </Grid>
            <ControlTemplate.Triggers>
              <Trigger Property="Tag" Value="doing">
                <Setter TargetName="Arc" Property="Visibility" Value="Visible"/>
                <Trigger.EnterActions>
                  <BeginStoryboard Name="Spin"><Storyboard RepeatBehavior="Forever">
                    <DoubleAnimation Storyboard.TargetName="Arc"
                                     Storyboard.TargetProperty="(UIElement.RenderTransform).(RotateTransform.Angle)"
                                     From="0" To="360" Duration="0:0:1.1"/>
                  </Storyboard></BeginStoryboard>
                </Trigger.EnterActions>
                <Trigger.ExitActions><RemoveStoryboard BeginStoryboardName="Spin"/></Trigger.ExitActions>
              </Trigger>
              <Trigger Property="Tag" Value="done">
                <Setter TargetName="Ring" Property="Visibility" Value="Collapsed"/>
                <Setter TargetName="Tick" Property="Visibility" Value="Visible"/>
              </Trigger>
              <Trigger Property="Tag" Value="failed">
                <Setter TargetName="Ring" Property="Visibility" Value="Collapsed"/>
                <Setter TargetName="Cross" Property="Visibility" Value="Visible"/>
              </Trigger>
              <Trigger Property="Tag" Value="skipped">
                <Setter TargetName="Ring" Property="Visibility" Value="Collapsed"/>
                <Setter TargetName="Dash" Property="Visibility" Value="Visible"/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Setter.Value>
      </Setter>
    </Style>
  </Window.Resources>
  <Viewbox Stretch="Uniform" StretchDirection="DownOnly">
    <Grid Width="760" Height="480" KeyboardNavigation.TabNavigation="Cycle">
      <Border Margin="14" Background="#050505" CornerRadius="22">
        <Border.Effect><DropShadowEffect Color="#000000" BlurRadius="24" ShadowDepth="3" Opacity="0.65"/></Border.Effect>
      </Border>
      <Border Margin="14" Background="#0D0D0E" BorderBrush="#29292B" BorderThickness="1" CornerRadius="22">
        <Grid x:Name="Main" Margin="19,14,19,18">
          <Grid.RowDefinitions><RowDefinition Height="49"/><RowDefinition Height="*"/></Grid.RowDefinitions>
          <DockPanel LastChildFill="True">
            <StackPanel DockPanel.Dock="Right" Orientation="Horizontal" VerticalAlignment="Top">
              <Button x:Name="Minimize" Width="34" Padding="0" Margin="0,0,6,0"
                      AutomationProperties.Name="Minimize">
                <Path Data="M 1,5 H 11" Stroke="#F4F4F2" StrokeThickness="1.5"/>
              </Button>
              <Button x:Name="Exit" Width="34" Padding="0" AutomationProperties.Name="Close">
                <Path Data="M 1,1 L 9,9 M 9,1 L 1,9" Stroke="#F4F4F2" StrokeThickness="1.5"/>
              </Button>
            </StackPanel>
            <Border x:Name="DragArea" Background="Transparent" Margin="0,0,12,4">
              <TextBlock x:Name="Caption" Margin="4,0,0,3" VerticalAlignment="Center"
                         FontSize="15" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
            </Border>
          </DockPanel>
          <Grid Grid.Row="1">
            <Grid.ColumnDefinitions><ColumnDefinition Width="222"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
            <Border Background="#050505" CornerRadius="13" Padding="15,15,12,9">
              <ScrollViewer VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled"
                            AutomationProperties.Name="Setup steps">
                <StackPanel x:Name="StepList"/>
              </ScrollViewer>
            </Border>
            <Grid Grid.Column="1" Margin="25,11,4,5">
              <Grid.RowDefinitions>
                <RowDefinition Height="*"/><RowDefinition Height="Auto"/>
                <RowDefinition Height="Auto"/><RowDefinition Height="Auto"/>
              </Grid.RowDefinitions>
              <ScrollViewer VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled"
                            AutomationProperties.Name="Setup status">
                <StackPanel x:Name="Copy" Margin="0,17,4,12">
                  <TextBlock x:Name="Heading" FontSize="33" FontWeight="SemiBold" LineHeight="39" TextWrapping="Wrap"/>
                  <TextBlock x:Name="Detail" Margin="0,12,0,0" FontSize="15"
                             Foreground="{StaticResource Muted}" TextWrapping="Wrap"/>
                </StackPanel>
              </ScrollViewer>
              <ScrollViewer Grid.Row="1" MaxHeight="106" VerticalScrollBarVisibility="Auto"
                            HorizontalScrollBarVisibility="Disabled" AutomationProperties.Name="Available actions">
                <WrapPanel x:Name="Actions" Margin="0,3,0,0"/>
              </ScrollViewer>
              <TextBlock x:Name="Countdown" Grid.Row="2" Margin="0,4,0,0" FontSize="13"
                         Foreground="{StaticResource Muted}" Visibility="Collapsed" TextWrapping="Wrap"/>
              <ProgressBar x:Name="Progress" Grid.Row="3" Height="5" Margin="0,16,0,5" Maximum="1"
                           AutomationProperties.Name="Setup progress">
                <ProgressBar.Template>
                  <ControlTemplate TargetType="ProgressBar">
                    <Grid x:Name="PART_Track" ClipToBounds="True">
                      <Border Background="#29292B" CornerRadius="2.5"/>
                      <Grid x:Name="PART_Indicator" HorizontalAlignment="Left" ClipToBounds="True">
                        <Border x:Name="Fill" Background="#FF3B30" CornerRadius="2.5"/>
                        <Border x:Name="Glint" Width="78" HorizontalAlignment="Left">
                          <Border.Background>
                            <LinearGradientBrush StartPoint="0,0" EndPoint="1,0">
                              <GradientStop Color="#00FFFFFF" Offset="0"/>
                              <GradientStop Color="#52FFFFFF" Offset="0.5"/>
                              <GradientStop Color="#00FFFFFF" Offset="1"/>
                            </LinearGradientBrush>
                          </Border.Background>
                          <Border.RenderTransform><TranslateTransform X="-78"/></Border.RenderTransform>
                        </Border>
                      </Grid>
                    </Grid>
                    <ControlTemplate.Triggers>
                      <EventTrigger RoutedEvent="FrameworkElement.Loaded">
                        <BeginStoryboard><Storyboard RepeatBehavior="Forever">
                          <DoubleAnimation Storyboard.TargetName="Glint"
                                           Storyboard.TargetProperty="(UIElement.RenderTransform).(TranslateTransform.X)"
                                           From="-78" To="465" Duration="0:0:2.7"/>
                        </Storyboard></BeginStoryboard>
                      </EventTrigger>
                      <Trigger Property="IsIndeterminate" Value="True">
                        <Setter TargetName="Fill" Property="Background" Value="#66302D"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </ProgressBar.Template>
              </ProgressBar>
            </Grid>
          </Grid>
        </Grid>
      </Border>
      <Grid x:Name="Confirm" Margin="15" Visibility="Collapsed" KeyboardNavigation.TabNavigation="Cycle">
        <Border Background="#B8050505" CornerRadius="21"/>
        <Border Background="#151517" BorderBrush="#414145" BorderThickness="1" CornerRadius="15"
                Padding="25" HorizontalAlignment="Center" VerticalAlignment="Center">
          <StackPanel>
            <TextBlock Text="Stop the setup?" FontSize="24" FontWeight="SemiBold" Margin="0,0,0,18"/>
            <StackPanel Orientation="Horizontal">
              <Button x:Name="Keep" Content="Keep going" AutomationProperties.Name="Keep going" Margin="0,0,8,0"/>
              <Button x:Name="Stop" Content="Stop" AutomationProperties.Name="Stop"/>
            </StackPanel>
          </StackPanel>
        </Border>
      </Grid>
    </Grid>
  </Viewbox>
</Window>
'@
        $reader = [System.Xml.XmlNodeReader]::new($layout)
        try { $sw.Window = [System.Windows.Markup.XamlReader]::Load($reader) }
        finally { $reader.Close() }

        foreach ($name in 'Main', 'Caption', 'DragArea', 'Minimize', 'Exit', 'StepList',
                'Copy', 'Heading', 'Detail', 'Actions', 'Countdown', 'Progress', 'Confirm', 'Keep', 'Stop') {
            $sw[$name] = $sw.Window.FindName($name)
        }
        $sw.Window.Title = $title
        $sw.Caption.Text = $title
        [System.Windows.Automation.AutomationProperties]::SetName($sw.Window, $title)
        $sw.Dispatcher = [System.Windows.Threading.Dispatcher]::CurrentDispatcher

        foreach ($step in $steps) {
            $row = [System.Windows.Controls.DockPanel]::new()
            $row.Margin = [System.Windows.Thickness]::new(0, 0, 0, 14)
            $marker = [System.Windows.Controls.ContentControl]::new()
            $marker.Style = $sw.Window.Resources['StepMarker']
            $marker.Tag = 'waiting'
            $marker.VerticalAlignment = 'Top'
            $marker.Margin = [System.Windows.Thickness]::new(0, 1, 9, 0)
            [void]$row.Children.Add($marker)

            $lines = [System.Windows.Controls.StackPanel]::new()
            $label = [System.Windows.Controls.TextBlock]::new()
            $label.Text = $step
            $label.TextWrapping = 'Wrap'
            $label.FontSize = 14
            $label.FontWeight = [System.Windows.FontWeights]::SemiBold
            [System.Windows.Automation.AutomationProperties]::SetName($label, ($step + ', Waiting'))
            [void]$lines.Children.Add($label)

            $detail = [System.Windows.Controls.TextBlock]::new()
            $detail.TextWrapping = 'Wrap'
            $detail.Foreground = $sw.Window.Resources['Muted']
            $detail.Margin = [System.Windows.Thickness]::new(0, 2, 0, 0)
            $detail.Visibility = 'Collapsed'
            [void]$lines.Children.Add($detail)
            [void]$row.Children.Add($lines)
            [void]$sw.StepList.Children.Add($row)
            $sw.Rows.Add(@{ Marker = $marker; Label = $label; Detail = $detail })
        }

        $sw.DragArea.Add_MouseLeftButtonDown({
            try { $sw.Window.DragMove() } catch {}
        })
        $sw.Minimize.Add_Click({ $sw.Window.WindowState = 'Minimized' })
        $sw.Exit.Add_Click({ $sw.Window.Close() })
        $sw.Keep.Add_Click({ Resume-SWWindow })
        $sw.Stop.Add_Click({
            $sw.AllowClose = $true
            $sw.Window.Close()
        })
        $sw.Window.Add_PreviewKeyDown({
            param($sender, $eventArgs)
            if ($eventArgs.Key -ne [System.Windows.Input.Key]::Escape) { return }
            $eventArgs.Handled = $true
            if ($sw.Confirming) { Resume-SWWindow } else { $sw.Window.Close() }
        })
        $sw.Window.Add_Closing({
            param($sender, $eventArgs)
            if ($sw.AllowClose) { return }
            foreach ($row in $sw.Rows) {
                if ($row.Marker.Tag -ne 'doing') { continue }
                $eventArgs.Cancel = $true
                if (-not $sw.Confirming) {
                    $sw.Confirming = $true
                    $sw.PreviousFocus = [System.Windows.Input.Keyboard]::FocusedElement
                    if ($null -ne $sw.Prompt -and $null -ne $sw.Prompt.Clock) {
                        $sw.Prompt.Clock.Stop()
                    }
                    $sw.Main.IsEnabled = $false
                    $sw.Confirm.Visibility = 'Visible'
                    $sw.Keep.IsDefault = $true
                    [void]$sw.Keep.Focus()
                }
                return
            }
        })
        $sw.Window.Add_Closed({
            $sw.Timer.Stop()
            $sw.Dispatcher.BeginInvokeShutdown([System.Windows.Threading.DispatcherPriority]::Background)
        })

        # A bounded drain leaves dispatcher time for paint and input.
        $sw.Timer = [System.Windows.Threading.DispatcherTimer]::new()
        $sw.Timer.Interval = [TimeSpan]::FromMilliseconds(35)
        $sw.Timer.Add_Tick({
            if ($sw.Picking) { return }
            Update-SWCountdown
            if ($null -ne $sw.DeferredFile) {
                if ($sw.Confirming) { return }
                $pendingFile = $sw.DeferredFile
                $sw.DeferredFile = $null
                Open-SWPicker $pendingFile
            }
            $message = $null
            for ($i = 0; $i -lt 48 -and $session.Queue.TryDequeue([ref]$message); $i++) {
                switch ($message.Kind) {
                    'step' { Set-SWRow $message }
                    'text' {
                        $sw.Heading.Foreground = $sw.Window.Resources['Ink']
                        Set-SWCopy $message.Text $message.Small
                    }
                    'progress' {
                        $sw.Progress.IsIndeterminate = ($message.Value -eq -1)
                        if ($message.Value -ge 0) { $sw.Progress.Value = $message.Value }
                    }
                    'ask' { Show-SWPrompt $message }
                    'end' {
                        $brush = if ($message.Good) { 'Good' } else { 'Bad' }
                        $sw.Heading.Foreground = $sw.Window.Resources[$brush]
                        $sw.Progress.IsIndeterminate = $false
                        if ($message.Good) { $sw.Progress.Value = 1 }
                        Show-SWPrompt $message
                    }
                    'file' {
                        if ($sw.Confirming) {
                            $sw.DeferredFile = $message
                            return
                        }
                        Open-SWPicker $message
                    }
                    'close' {
                        $sw.CloseReplies.Add($message.Reply)
                        if (-not $sw.Confirming) { $sw.Window.Close() }
                        return
                    }
                }
            }
        })

        # Keep the whole card in the work area when high scaling leaves fewer DIPs.
        $area = [System.Windows.SystemParameters]::WorkArea
        $scale = [Math]::Min(1, [Math]::Min($area.Width / 760, $area.Height / 480))
        if ($scale -gt 0) {
            $sw.Window.Width = [Math]::Floor(760 * $scale)
            $sw.Window.Height = [Math]::Floor(480 * $scale)
            $sw.Window.Left = $area.Left + ($area.Width - $sw.Window.Width) / 2
            $sw.Window.Top = $area.Top + ($area.Height - $sw.Window.Height) / 2
        }

        $sw.Heading.Text = $title
        Set-SWFade $sw.Window 0 210
        $sw.Window.Show()
        $sw.Timer.Start()
        $session.Started = $true
        $session.Ready.Set()
        [System.Windows.Threading.Dispatcher]::Run()
    } catch {
        # A startup failure is reported through Ready and Started.
    } finally {
        if ($null -ne $sw.Timer) { $sw.Timer.Stop() }
        $session.Closed.Set()
        $session.Ready.Set()
    }
}

function Remove-SetupWorker($session) {
    if ($null -ne $session.Worker) {
        if ($null -ne $session.Invocation) {
            try { [void]$session.Worker.EndInvoke($session.Invocation) } catch {}
        }
        $session.Worker.Dispose()
        $session.Worker = $null
    }
    if ($null -ne $session.Runspace) {
        $session.Runspace.Dispose()
        $session.Runspace = $null
    }
}

function Open-SetupWindow {
    param(
        [Parameter(Mandatory)][string]$Title,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$Steps,
        [switch]$Hidden
    )

    if ($null -ne $script:SetupSession -and -not (Test-SetupClosed)) { return }
    $session = [hashtable]::Synchronized(@{
        Mode = 'Console'
        Queue = [System.Collections.Concurrent.ConcurrentQueue[object]]::new()
        Ready = [System.Threading.ManualResetEventSlim]::new()
        Closed = [System.Threading.ManualResetEventSlim]::new()
        Log = [System.Collections.Generic.List[string]]::new()
        Started = $false
        Runspace = $null
        Worker = $null
        Invocation = $null
    })
    $script:SetupSession = $session

    if ($Hidden) {
        $session.Mode = 'Hidden'
        $session.Log.Add($Title)
        foreach ($step in $Steps) { $session.Log.Add($step) }
        return
    }

    try {
        $session.Runspace = [runspacefactory]::CreateRunspace()
        $session.Runspace.ApartmentState = 'STA'
        $session.Runspace.ThreadOptions = 'ReuseThread'
        $session.Runspace.Open()
        $session.Worker = [powershell]::Create()
        $session.Worker.Runspace = $session.Runspace
        [void]$session.Worker.AddScript($script:SetupWorker.ToString()).
            AddArgument($session).AddArgument($Title).AddArgument($Steps)
        $session.Invocation = $session.Worker.BeginInvoke()
        while (-not $session.Ready.Wait(50) -and -not $session.Invocation.IsCompleted) {}
        if ($session.Started) {
            $session.Mode = 'Window'
            return
        }
    } catch {}

    Remove-SetupWorker $session
    $session.Closed.Reset()
    try {
        if (!('Friends.SetupConsole' -as [type])) {
            Add-Type -Name SetupConsole -Namespace Friends -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern System.IntPtr GetConsoleWindow();
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool ShowWindow(System.IntPtr window, int how);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsWindowVisible(System.IntPtr window);
'@
        }
        $handle = [Friends.SetupConsole]::GetConsoleWindow()
        if (!$handle.ToInt64() -or [Console]::IsInputRedirected) { throw 'No console' }
        [void][Friends.SetupConsole]::ShowWindow($handle, 8)
        if (![Friends.SetupConsole]::IsWindowVisible($handle)) { throw 'Hidden console' }
    } catch { $session.Closed.Set(); return }
    Write-Host $Title
    foreach ($step in $Steps) { Write-Host ('  ' + $step) }
}

function Get-SetupLog {
    if ($null -ne $script:SetupSession) { $script:SetupSession.Log.ToArray() }
}

function Test-SetupClosed {
    $session = $script:SetupSession
    if ($null -eq $session) { return $true }
    if (-not $session.Closed.IsSet) { return $false }
    Remove-SetupWorker $session
    return $true
}

function Send-SetupUpdate($message, [string[]]$lines) {
    if (Test-SetupClosed) { return }
    $session = $script:SetupSession
    if ($session.Mode -eq 'Window') {
        $session.Queue.Enqueue($message)
        return
    }
    foreach ($line in $lines) {
        if (-not $line) { continue }
        if ($session.Mode -eq 'Hidden') { $session.Log.Add($line) }
        else { Write-Host $line }
    }
}

function Set-SetupStep {
    param(
        [Parameter(Mandatory, Position=0)][int]$Index,
        [ValidateSet('doing', 'done', 'failed', 'skipped')][string]$State,
        [AllowEmptyString()][string]$Text
    )
    $message = @{ Kind = 'step'; Index = $Index }
    $lines = @()
    if ($PSBoundParameters.ContainsKey('State')) {
        $message.State = $State.ToLowerInvariant()
        $lines += ('{0}. {1}' -f ($Index + 1), $message.State)
    }
    if ($PSBoundParameters.ContainsKey('Text')) {
        $message.Text = $Text
        $lines += $Text
    }
    Send-SetupUpdate $message $lines
}

function Set-SetupText {
    param(
        [Parameter(Mandatory, Position=0)][AllowEmptyString()][string]$Text,
        [Parameter(Position=1)][string]$Small
    )
    Send-SetupUpdate @{ Kind = 'text'; Text = $Text; Small = $Small } @($Text, $Small)
}

function Set-SetupProgress {
    param(
        [Parameter(Mandatory, Position=0)]
        [ValidateScript({ $_ -eq -1 -or ($_ -ge 0 -and $_ -le 1) })][double]$Value
    )
    $line = if ($Value -eq -1) { 'Working...' } else { '{0:P0}' -f $Value }
    Send-SetupUpdate @{ Kind = 'progress'; Value = $Value } @($line)
}

function Invoke-SetupRequest($message, $closedResult) {
    if (Test-SetupClosed) { return $closedResult }
    $session = $script:SetupSession
    $message.Reply = [System.Threading.Tasks.TaskCompletionSource[object]]::new()
    $session.Queue.Enqueue($message)
    while (-not $message.Reply.Task.Wait(50)) {
        if ($session.Closed.IsSet) {
            Remove-SetupWorker $session
            return $closedResult
        }
    }
    return $message.Reply.Task.Result
}

function Read-SetupChoice($message) {
    Write-Host $message.Text
    if ($message.Small) { Write-Host $message.Small }
    for ($i = 0; $i -lt $message.Buttons.Count; $i++) {
        Write-Host ('  {0}. {1}' -f ($i + 1), $message.Buttons[$i])
    }

    if ($message.After -lt 0) {
        while ($true) {
            try { $answer = Read-Host -Prompt ('Choose [{0}]' -f ($message.Default + 1)) -ErrorAction Stop }
            catch { return -1 }
            if ([string]::IsNullOrWhiteSpace($answer)) { return -1 }
            $number = 0
            if ([int]::TryParse($answer, [ref]$number) -and $number -ge 1 -and $number -le $message.Buttons.Count) {
                return ($number - 1)
            }
        }
    }

    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $last = -1
    $digits = ''
    while ($clock.Elapsed.TotalSeconds -lt $message.After) {
        $remaining = [Math]::Ceiling($message.After - $clock.Elapsed.TotalSeconds)
        if ($remaining -ne $last) {
            Write-Host ('{0} in {1} s. Type a choice and press Enter.' -f $message.Buttons[$message.Default], $remaining)
            $last = $remaining
        }
        try {
            if ([Console]::KeyAvailable) {
                $key = [Console]::ReadKey($true)
                if ($key.Key -eq 'Escape') { return -1 }
                if ($key.Key -eq 'Enter') {
                    if (-not $digits) { return $message.Default }
                    $number = 0
                    if ([int]::TryParse($digits, [ref]$number) -and $number -ge 1 -and $number -le $message.Buttons.Count) {
                        return ($number - 1)
                    }
                    $digits = ''
                } elseif ($key.Key -eq 'Backspace' -and $digits) {
                    $digits = $digits.Substring(0, $digits.Length - 1)
                } elseif ($key.KeyChar -cmatch '^[0-9]$' -and $digits.Length -lt 10) {
                    $digits += $key.KeyChar
                }
            }
        } catch { return -1 }
        Start-Sleep -Milliseconds 40
    }
    return $message.Default
}

function Invoke-SetupChoice($message) {
    if (Test-SetupClosed) { return -1 }
    $session = $script:SetupSession
    switch ($session.Mode) {
        'Hidden' {
            $session.Log.Add($message.Text)
            if ($message.Small) { $session.Log.Add($message.Small) }
            foreach ($label in $message.Buttons) { $session.Log.Add($label) }
            return $message.Default
        }
        'Console' { return (Read-SetupChoice $message) }
        'Window' { return (Invoke-SetupRequest $message -1) }
    }
}

function Ask-Setup {
    param(
        [Parameter(Mandatory)][string]$Question,
        [string]$Small,
        [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string[]]$Buttons,
        [int]$Default = 0,
        [double]$After = -1
    )
    if ($Default -lt 0 -or $Default -ge $Buttons.Count) { $Default = 0 }
    if ([double]::IsNaN($After) -or [double]::IsInfinity($After)) { $After = -1 }
    Invoke-SetupChoice @{
        Kind = 'ask'; Text = $Question; Small = $Small
        Buttons = $Buttons; Default = $Default; After = $After
    }
}

function Select-SetupFile {
    param([Parameter(Mandatory)][string]$Title, [Parameter(Mandatory)][string]$Filter)
    if (Test-SetupClosed) { return '' }
    switch ($script:SetupSession.Mode) {
        'Hidden' { return '' }
        'Window' { return (Invoke-SetupRequest @{ Kind = 'file'; Title = $Title; Filter = $Filter } '') }
        'Console' {
            try {
                $path = Read-Host -Prompt ($Title + ' (enter a file path)') -ErrorAction Stop
                if ($path -and [IO.File]::Exists($path.Trim('"'))) {
                    return [IO.Path]::GetFullPath($path.Trim('"'))
                }
            } catch {}
            return ''
        }
    }
}

function Show-SetupEnd {
    param(
        [Parameter(Mandatory)][bool]$Good,
        [Parameter(Mandatory)][string]$Text,
        [Parameter(Mandatory)][AllowEmptyString()][string]$Small,
        [ValidateNotNullOrEmpty()][string[]]$Buttons = @('Close')
    )
    Invoke-SetupChoice @{
        Kind = 'end'; Good = $Good; Text = $Text; Small = $Small
        Buttons = $Buttons; Default = 0; After = -1
    }
}

function Close-SetupWindow {
    if (Test-SetupClosed) { return }
    if ($script:SetupSession.Mode -eq 'Window') {
        [void](Invoke-SetupRequest @{ Kind = 'close' } $false)
    } else {
        $script:SetupSession.Closed.Set()
    }
}
