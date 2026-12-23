Option Explicit On

Imports System.Threading
Imports System.Windows.Forms
Imports System.Text
Imports System.Drawing
Imports System.Data
Imports System.IO
Imports System
Imports System.Net.Mail
Imports System.Net

Imports System.Reflection
Imports System.Xml
Imports System.Diagnostics

Imports uPLibrary.Networking.M2Mqtt
Imports uPLibrary.Networking.M2Mqtt.Messages

Public Class PluginForm

#Region "Declarations"

    Public UC As Plugininterface.Entry
    Dim PluginMain As UCCNCplugin
    Dim MustClose As Boolean = False

Public publishingEnabled As Boolean
    Public LEDState(0 To 5) As Boolean

    ' Typed references to the five custom-LED-row controls, indexed 0-4 for rows 1-5.
    ' Replaces the old Controls.Find-by-name lookups, which were case-insensitive but
    ' fragile and carried a runtime "control not found" fallback path.
    Private LEDRowEnableChecks() As CheckBox
    Private LEDRowNumberCombos() As ComboBox
    Private LEDRowTriggerChecks() As CheckBox
    Private LEDRowMessageBoxes() As TextBox

Private goingtoclose As Boolean = False
    Private closeDialogResult As DialogResult

    Dim client As MqttClient

    ' Always-on watchdog for the run-start/end events. Dust collector commands must work
    ' even when status publishing is disabled, so they are consumed here rather than in
    ' the publishing timer. 100ms is well below the 25Hz loop rate, so commands fire
    ' roughly as soon as the RUN LED changes.
    Private dcTimer As System.Windows.Forms.Timer
    Private Const DC_POLL_INTERVAL_MS As Integer = 100

    Dim ReceivedMessages As StringBuilder = New StringBuilder(4096)
    Dim receivedMessagesLock As New Object() ' Thread safety for ReceivedMessages StringBuilder

    ' Topics the user subscribed to, with their QoS. Re-applied after every successful
    ' (re)connection, because M2Mqtt ties subscriptions to the client instance and
    ' Connect() builds a new client each time. Touched on the UI thread only.
    Private Subscriptions As New Dictionary(Of String, Byte)

    Dim deviceName As String = My.Settings.MachineName

    ' Reconnection state
    Private reconnectTimer As System.Windows.Forms.Timer
    Private reconnectAttempts As Integer = 0
    Private intentionalDisconnect As Boolean = False
    ' True once retry-during-run has begun; cleared on a successful connection
    Private persistentReconnect As Boolean = False
    Private Const MAX_RECONNECT_ATTEMPTS As Integer = 10
    Private Const BASE_RECONNECT_DELAY_MS As Integer = 1000
    ' While a G-code run is active, retry every minute until the broker is back
    ' instead of giving up after MAX_RECONNECT_ATTEMPTS
    Private Const PERSISTENT_RECONNECT_INTERVAL_MS As Integer = 60000

    ' UCCNC LED number constants (for faultcheck and status monitoring)
    Private Const LED_RESET As Integer = 25
    Private Const LED_HARD_LIMIT As Integer = 26
    Private Const LED_SOFT_LIMIT As Integer = 268
    Private Const LED_SPINDLE_CW As Integer = 50
    Private Const LED_SPINDLE_CCW As Integer = 51
    Private Const LED_RUN As Integer = 54
    Private Const LED_ESTOP As Integer = 36

    ' UCCNC field numbers (for Getfield calls)
    Private Const FIELD_TOTAL_LINES As Integer = 894
    Private Const FIELD_RUN_TIME As Integer = 898

#End Region

#Region "Form Start/End"

    Public Sub New(CallerPluginMain As UCCNCplugin)
        Me.UC = CallerPluginMain.UC
        Me.PluginMain = CallerPluginMain
        InitializeComponent()
        InitLEDRowControls()
    End Sub

    ' Builds the typed arrays that replace the Controls.Find-by-name lookups for the
    ' five custom-LED-row controls. Called once from the constructor, after InitializeComponent
    ' has created the controls.
    Private Sub InitLEDRowControls()
        LEDRowEnableChecks = New CheckBox() {CheckBox1, CheckBox2, CheckBox3, CheckBox4, CheckBox5}
        ' Row 1's combo is named comboBox1 (lowercase) while rows 2-5 are ComboBox2-ComboBox5
        ' (uppercase); the typed fields reference each control correctly regardless.
        LEDRowNumberCombos = New ComboBox() {comboBox1, ComboBox2, ComboBox3, ComboBox4, ComboBox5}
        LEDRowTriggerChecks = New CheckBox() {chkboxLED1, chkboxLED2, chkboxLED3, chkboxLED4, chkboxLED5}
        LEDRowMessageBoxes = New TextBox() {txtboxLED1Msg, txtboxLED2Msg, txtboxLED3Msg, txtboxLED4Msg, txtboxLED5Msg}
    End Sub

    Private Sub PluginForm_Load(sender As System.Object, e As System.EventArgs) Handles MyBase.Load

        '================Tool Tray Icon
        NotifyIcon1.BalloonTipIcon = ToolTipIcon.Info
        NotifyIcon1.BalloonTipText = "UC_MQTT"
        NotifyIcon1.BalloonTipTitle = "UC MQTT is running"
        NotifyIcon1.ShowBalloonTip(2000)

        btnEngableToggle.Text = "Click to enable"
        btnEngableToggle.BackColor = Color.PaleVioletRed

        ' Always-on watchdog for the run-start/end events (dust collector)
        dcTimer = New System.Windows.Forms.Timer()
        AddHandler dcTimer.Tick, AddressOf DcTimer_Tick
        dcTimer.Interval = DC_POLL_INTERVAL_MS
        dcTimer.Start()

        '====================

        '=====================

        publishingEnabled = False

        '======= over-ride by loading saved settings
        Try
            Dim xmlpath As String = Application.StartupPath & "\plugins\UC MQTT.xml"

            Dim serializer As New FormSerialisor
            serializer.Deserialise(Me, xmlpath)
        Catch ex As Exception
            ' No modal dialog at startup; the error is logged for debugging
            LogError("XML settings load error", ex)
        End Try

        tbBroker.Text = My.Settings.Broker
        tbMachineTopic.Text = My.Settings.MachineName
        tbPort.Text = My.Settings.Port
        cbAutoConnect.Checked = My.Settings.autoConnect
        chkboxAutoEnable.Checked = My.Settings.autoEnable
        cbDCOff.Checked = My.Settings.dcOffEnabled
        cbDCShutdownOff.Checked = My.Settings.dcShutdownOffEnabled
        tbDCTopic.Text = My.Settings.dcTopic
        cbDCOn.Checked = My.Settings.dcOnEnabled
        tbDCOnCmd.Text = My.Settings.dcOnCmd
        tbDCOffCmd.Text = My.Settings.dcOffCmd
        cbUseLogin.Checked = My.Settings.useLogin
        tbUser.Text = My.Settings.MqttUser
        tbPassword.Text = UnprotectPassword(My.Settings.MqttPassword)
        SetupToolTips()
        tbUser.Enabled = cbUseLogin.Checked
        tbPassword.Enabled = cbUseLogin.Checked

        ' Keep the cached device name in sync with the (possibly restored) control value
        deviceName = tbMachineTopic.Text.Trim()

        ' ==== Setup buttons/LEDs

        If chkboxLED1.Checked Then
            chkboxLED1.Text = "LED ON"
            chkboxLED1.BackColor = Color.PaleGreen
            LEDState(1) = True

        Else
            chkboxLED1.Text = "LED OFF"
            chkboxLED1.BackColor = Color.PaleVioletRed
            LEDState(1) = False
        End If

        If chkboxLED2.Checked Then
            chkboxLED2.Text = "LED ON"
            chkboxLED2.BackColor = Color.PaleGreen
            LEDState(2) = True

        Else
            chkboxLED2.Text = "LED OFF"
            chkboxLED2.BackColor = Color.PaleVioletRed
            LEDState(2) = False
        End If

        If chkboxLED3.Checked Then
            chkboxLED3.Text = "LED ON"
            chkboxLED3.BackColor = Color.PaleGreen
            LEDState(3) = True

        Else
            chkboxLED3.Text = "LED OFF"
            chkboxLED3.BackColor = Color.PaleVioletRed
            LEDState(3) = False
        End If

        If chkboxLED4.Checked Then
            chkboxLED4.Text = "LED ON"
            chkboxLED4.BackColor = Color.PaleGreen
            LEDState(4) = True

        Else
            chkboxLED4.Text = "LED OFF"
            chkboxLED4.BackColor = Color.PaleVioletRed
            LEDState(4) = False
        End If

        If chkboxLED5.Checked Then
            chkboxLED5.Text = "LED ON"
            chkboxLED5.BackColor = Color.PaleGreen
            LEDState(5) = True

        Else
            chkboxLED5.Text = "LED OFF"
            chkboxLED5.BackColor = Color.PaleVioletRed
            LEDState(5) = False
        End If

        If Not CheckBox1.Checked Then
            comboBox1.Enabled = False
            chkboxLED1.Enabled = False
        Else
            comboBox1.Enabled = True
            chkboxLED1.Enabled = True
        End If

        If Not CheckBox2.Checked Then
            ComboBox2.Enabled = False
            chkboxLED2.Enabled = False
        Else
            ComboBox2.Enabled = True
            chkboxLED2.Enabled = True
        End If

        If Not CheckBox3.Checked Then
            ComboBox3.Enabled = False
            chkboxLED3.Enabled = False
        Else
            ComboBox3.Enabled = True
            chkboxLED3.Enabled = True
        End If

        If Not CheckBox4.Checked Then
            ComboBox4.Enabled = False
            chkboxLED4.Enabled = False
        Else
            ComboBox4.Enabled = True
            chkboxLED4.Enabled = True
        End If

        If Not CheckBox5.Checked Then
            ComboBox5.Enabled = False
            chkboxLED5.Enabled = False
        Else
            ComboBox5.Enabled = True
            chkboxLED5.Enabled = True
        End If
        '================================================

    End Sub

    Private Sub PluginForm_Shown(sender As Object, e As EventArgs) Handles MyBase.Shown
        If My.Settings.autoConnect = True Then
            Try
                cbAutoConnect.Checked = True
                Connect()
            Catch ex As Exception
                LogError("Auto-connect on startup failed", ex)
            End Try
        End If

        If My.Settings.autoEnable = True Then
            AutoEnableToolStripMenuItem.Checked = True
            chkboxAutoEnable.Checked = True

            EnablePublishing()

        End If
    End Sub

    Private Sub PluginForm_FormClosing(sender As System.Object, e As System.Windows.Forms.FormClosingEventArgs) Handles MyBase.FormClosing
        ' Do not close the form when the red X button is pressed
        ' But start a Thread which will stop the Loop call from the UCCNC
        ' to prevent the form closing while there is a GUI update in the Loop event

        ' Shutdown (or Closeform) already did the cleanup, let the form close without prompting
        If MustClose Then Return

        If goingtoclose = False Then

            closeDialogResult = MessageBox.Show("OK to close, Cancel to minimize to taskbar.", "Close?", MessageBoxButtons.OKCancel, MessageBoxIcon.Information)

        End If

        If closeDialogResult = DialogResult.Cancel Then

            e.Cancel = True
            Me.WindowState = FormWindowState.Minimized

        Else

            If Not MustClose Then
                goingtoclose = True
                e.Cancel = True
                Dim thrClose As New Thread(Sub() Closeform())
                thrClose.CurrentCulture = Thread.CurrentThread.CurrentCulture ' Preserve regional settings
                thrClose.Start()
            Else
                ' Form is closing here...

            End If

        End If

    End Sub

    Public Sub Closeform()

        StopLoopAndDisconnect()

        ' Set the mustclose variable to true and call the .Close() function to close the Form
        ' on the UI thread
        MustClose = True
        If Me.IsHandleCreated AndAlso Me.InvokeRequired Then
            Me.BeginInvoke(Sub() Me.Close())
        Else
            Me.Close()
        End If
    End Sub

    ' Called by the plugin when UCCNC is shutting down: close without prompting or spawning a thread
    Public Sub ShutdownClose()
        If Me.IsHandleCreated AndAlso Me.InvokeRequired Then
            Me.Invoke(Sub() ShutdownClose())
            Return
        End If

        goingtoclose = True
        StopLoopAndDisconnect()
        MustClose = True
        Me.Close()
    End Sub

    Private Sub StopLoopAndDisconnect()
        timerUpdate.Enabled = False

        ' Stop the always-on dust collector watchdog
        If dcTimer IsNot Nothing Then
            dcTimer.Stop()
        End If

        ' Clear the last known readings so listeners (e.g. Home Assistant) don't keep
        ' showing stale values after shutdown. Must happen while still connected.
        PublishBlankStates()

        ' Switch the dust collector off if the shutdown interrupts a run; the normal
        ' end-of-run trigger never fires in that case
        If cbDCShutdownOff.Checked Then SendDCOffOnShutdown()

        ' Stop the Loop event to update the GUI
        PluginMain.LoopStop = True
        ' Wait until the loop exited, but never hang forever
        Dim sw As Stopwatch = Stopwatch.StartNew()
        While PluginMain.LoopWorking AndAlso sw.ElapsedMilliseconds < 1000
            Thread.Sleep(10)
        End While

        ' Stop any pending reconnect and disconnect without blocking on an unresponsive broker
        intentionalDisconnect = True
        persistentReconnect = False
        If reconnectTimer IsNot Nothing Then
            reconnectTimer.Stop()
        End If

        Dim c As MqttClient = client
        If c IsNot Nothing Then
            RemoveHandler c.ConnectionClosed, AddressOf Client_Disconnect
            Try
                If c.IsConnected Then
                    Dim t As New Thread(Sub()
                                            Try
                                                c.Disconnect()
                                            Catch ex As Exception
                                                LogError("Disconnect failed", ex)
                                            End Try
                                        End Sub)
                    t.IsBackground = True
                    t.Start()
                    t.Join(2000)
                End If
            Catch ex As Exception
                LogError("Disconnect setup failed", ex)
            End Try
        End If
    End Sub

#End Region

#Region "MQTT Import"


    Private Sub Connect()
        ' Validate broker address before attempting connection
        If String.IsNullOrWhiteSpace(tbBroker.Text) Then
            ToolStripStatusLabel1.Text = "Please enter a valid Broker IP address or Hostname"
            LogError("Connect validation failed", New Exception("Broker address is empty"))
            Return
        End If
        
        ' Validate machine name
        If String.IsNullOrWhiteSpace(tbMachineTopic.Text) Then
            ToolStripStatusLabel1.Text = "Please enter a valid Machine Name"
            LogError("Connect validation failed", New Exception("Machine name is empty"))
            Return
        End If
        
        ' Validate port if provided
        Dim BrokerPort As Integer = 1883
        If Not String.IsNullOrWhiteSpace(tbPort.Text) Then
            If Not Integer.TryParse(tbPort.Text, BrokerPort) OrElse BrokerPort < 1 OrElse BrokerPort > 65535 Then
                ToolStripStatusLabel1.Text = "Invalid port number (must be 1-65535)"
                LogError("Connect validation failed", New Exception($"Invalid port: {tbPort.Text}"))
                Return
            End If
        End If

        Try
            ' Tear down any previous client so its socket and event handlers don't leak
            DisposeClient()

            'Setup the port
            client = New MqttClient(tbBroker.Text, BrokerPort, False, Nothing, Nothing, MqttSslProtocols.None)

            Dim clientId As String = Guid.NewGuid().ToString()

            AddHandler client.MqttMsgPublishReceived, AddressOf Client_MqttMsgPublishReceived
            AddHandler client.ConnectionClosed, AddressOf Client_Disconnect

            intentionalDisconnect = False

            If cbUseLogin.Checked AndAlso tbUser.Text.Length <> 0 Then
                client.Connect(clientId, tbUser.Text, tbPassword.Text)
            Else
                ' Anonymous connection
                client.Connect(clientId)
            End If

            If client.IsConnected Then
                ToolStripStatusLabel1.Text = "Connected to " + "'" + tbBroker.Text + "'"
                reconnectAttempts = 0 ' Reset reconnect counter on successful connection
                ' A successful connect (manual or automatic) ends any pending auto-reconnect
                persistentReconnect = False
                If reconnectTimer IsNot Nothing Then reconnectTimer.Stop()
                LogInfo($"Connected to broker {tbBroker.Text}:{BrokerPort}")
                ' This is a new client instance, so re-send any subscriptions the user made
                ResubscribeAll()
            Else
                ToolStripStatusLabel1.Text = "Disconnected"
                LogError("Connection failed", New Exception("Client not connected after Connect() call"))
            End If

        Catch ex As Exception
            ' No modal dialog here: Connect() also runs on every auto-reconnect attempt,
            ' and a modal dialog would block the UI thread and the reconnect timer
            ToolStripStatusLabel1.Text = "Connection error: " & ex.Message
            LogError("MQTT connection error", ex)
        End Try
    End Sub

    ' Detach event handlers and disconnect the current client, so a replaced or
    ' disconnected client can't fire stale events or leak its socket.
    ' M2Mqtt's MqttClient has no Dispose method; Disconnect() closes the socket.
    Private Sub DisposeClient()
        Dim c As MqttClient = client
        client = Nothing
        If c Is Nothing Then Return

        RemoveHandler c.ConnectionClosed, AddressOf Client_Disconnect
        RemoveHandler c.MqttMsgPublishReceived, AddressOf Client_MqttMsgPublishReceived
        Try
            If c.IsConnected Then c.Disconnect()
        Catch ex As Exception
            LogError("Disconnect of old client failed", ex)
        End Try
    End Sub

    Private Sub cbUseLogin_CheckedChanged(sender As Object, e As EventArgs) Handles cbUseLogin.CheckedChanged
        tbUser.Enabled = cbUseLogin.Checked
        tbPassword.Enabled = cbUseLogin.Checked
    End Sub

    ' Password is stored per-Windows-user using DPAPI, not as plain text
    Private Function ProtectPassword(plain As String) As String
        If String.IsNullOrEmpty(plain) Then Return ""
        Dim data = System.Security.Cryptography.ProtectedData.Protect(
            System.Text.Encoding.UTF8.GetBytes(plain), Nothing,
            System.Security.Cryptography.DataProtectionScope.CurrentUser)
        Return Convert.ToBase64String(data)
    End Function

    Private Function UnprotectPassword(stored As String) As String
        If String.IsNullOrEmpty(stored) Then Return ""
        Try
            Dim data = System.Security.Cryptography.ProtectedData.Unprotect(
                Convert.FromBase64String(stored), Nothing,
                System.Security.Cryptography.DataProtectionScope.CurrentUser)
            Return System.Text.Encoding.UTF8.GetString(data)
        Catch
            Return ""
        End Try
    End Function

    ' QoS level (0-2) from a QoS dropdown; defaults to 0 if nothing is selected
    Private Function SelectedQos(cb As ComboBox) As Byte
        Return CByte(Math.Max(0, Math.Min(2, cb.SelectedIndex)))
    End Function

    ' Log errors to a file for debugging. Never throws.
    Public Sub LogError(context As String, ex As Exception)
        LogWriter.ErrorEntry(context, ex)
    End Sub

    ' Log general info messages. Never throws.
    Public Sub LogInfo(message As String)
        LogWriter.InfoEntry(message)
    End Sub

#Region "Tool tips"

    Private ReadOnly tips As New ToolTip() With {.AutoPopDelay = 25000, .InitialDelay = 400, .ReshowDelay = 200, .ShowAlways = True}

    Private Sub Tip(text As String, ParamArray controls() As Control)
        For Each c As Control In controls
            If c IsNot Nothing Then tips.SetToolTip(c, text)
        Next
    End Sub

    Private Sub SetupToolTips()
        ' ---- Config (broker connection)
        Tip("Host name or IP address of your MQTT broker (e.g. Mosquitto), such as 192.168.1.50 or homeassistant.local.", Label13, tbBroker)
        Tip("TCP port of the broker. The standard unencrypted MQTT port is 1883. Leave blank to use 1883.", Label17, tbPort)
        Tip("Leave unchecked to connect anonymously (no user name or password)." & vbCrLf &
            "Check it if your broker has allow_anonymous false or a password file configured.", cbUseLogin)
        Tip("MQTT user name configured on the broker. Only used when 'Broker requires login' is checked.", lblUser, tbUser)
        Tip("MQTT password for the user. Only used when 'Broker requires login' is checked." & vbCrLf &
            "It is saved encrypted for the current Windows user and is not written to the plugin XML file.", lblPassword, tbPassword)
        Tip("Connect to the broker using the settings above.", btnConnect)
        Tip("Disconnect from the broker.", btnDisconnect)

        ' ---- Entity discovery / dust collector
        Tip("Name used as the first part of every topic this plugin publishes: <name>/<entity>/state." & vbCrLf &
            "It is also the device name shown in Home Assistant.", Label5, tbMachineTopic)
        Tip("Publishes Home Assistant MQTT Discovery messages so the machine's sensors appear automatically in Home Assistant." & vbCrLf &
            "You must be connected to the broker first.", Button1)
        Tip("Connect to the broker automatically when UCCNC starts and loads this plugin.", cbAutoConnect)
        Tip("When checked, the plugin publishes the OFF command below to the topic at right when a G-code run finishes (RUN LED drops)." & vbCrLf &
            "Uncheck it if you do not want the dust collector command sent. Only sent while connected.", cbDCOff)
        Tip("Topic that receives the dust collector commands, for example DustCollector. The payload is the command text from the ON/OFF boxes.", lblDCTopic, tbDCTopic)
        Tip("When checked, the plugin publishes the ON command below to the topic at right as soon as a G-code run starts (RUN LED turns on)." & vbCrLf &
            "Only sent while connected.", cbDCOn)
        Tip("Command published to the dust collector topic when a run starts. Default ON. Change it if your relay or board expects different text.", lblDCOnCmd, tbDCOnCmd)
        Tip("Command published to the dust collector topic when a run ends. Default OFF. Change it if your relay or board expects different text.", lblDCOffCmd, tbDCOffCmd)
        Tip("When checked, the plugin publishes the OFF command to the dust collector topic when the plugin closes or UCCNC shuts down, so a collector left on by an interrupted run is switched off.", cbDCShutdownOff)
        Tip("Sends the ON command from the box below right now (even if the start-of-run option is unchecked) to test your wiring/automation.", btnDCTestOn)
        Tip("Sends the OFF command from the box below right now (even if the end-of-run option is unchecked) to test your wiring/automation.", Button2)

        ' ---- Publish test
        Tip("Topic to publish the test message to.", Label15, tbTestTopic)
        Tip("Text payload sent when you click 'Publish Test'.", Label14, rtbTestMessage)
        Tip("Quality of Service for published messages (also used for all machine status messages):" & vbCrLf &
            "0 = at most once, 1 = at least once, 2 = exactly once.", Label16, cbQOS)
        Tip("Publish the test message to the test topic.", btnPublish)
        Tip("Publishes an empty message to the test topic, which clears any retained message there.", btnDeleteTest)

        ' ---- Subscribe
        Tip("Topic to listen to. MQTT wildcards work: + matches one level, # matches everything below.", Label10, TextBox3)
        Tip("Quality of Service requested for the subscription (0, 1 or 2).", Label11, ComboBox6)
        Tip("Subscribe to the topic. Received messages are listed below. Subscriptions are re-applied automatically after a reconnect.", btnSubscribe)
        Tip("Clear the received-messages box.", btnClear)
        Tip("Messages received on subscribed topics appear here.", Label12, RichTextBox2)

        ' ---- Enable / save
        Tip("Turns status publishing on or off. Needs a broker connection. Also toggled by double-clicking the tray icon.", btnEngableToggle)
        Tip("When checked, status publishing is enabled automatically at startup (after connecting).", chkboxAutoEnable)
        Tip("Saves all settings on this plugin (connection, topics, event selections and messages).", btnSaveSettings)

        ' ---- Message Setup tab
        Tip("Publishes the UCCNC E-stop / Reset state as <machine>/estop_status/state (Estop or Cleared).", ChkBoxEstop)
        Tip("Publishes limit state as <machine>/limit_status/state (Hard Limit, Soft Limit or Cleared).", chkboxLimit)
        Tip("Publishes run state as <machine>/run_status/state (Running or Idle).", chkboxCycleDone)
        Tip("Publishes spindle state as <machine>/spindle_status/state (Running when spindle CW or CCW is on, otherwise Idle).", chkboxSpindle)
        Tip("Seconds. Sets how often status is published.", Label9, nudUpdateRate)
        Tip("Opens the help file listing UCCNC LED numbers you can monitor.", btnLEDHelp)

        For i As Integer = 1 To 5
            Dim n As Integer = i
            Tip("Enable monitoring of this user-defined UCCNC LED.", LEDRowEnableChecks(n - 1))
            Tip("UCCNC LED number to monitor for this row. See the LED codes help file.", LEDRowNumberCombos(n - 1))
            Tip("Click to choose which LED state (ON or OFF) counts as the trigger for this row.", LEDRowTriggerChecks(n - 1))
            Tip("Message text to send when this LED reaches the selected state." & vbCrLf &
                "Published to <machine>/led" & n & "_state/state while publishing is enabled.", LEDRowMessageBoxes(n - 1))
        Next
    End Sub

#End Region

    Private Sub mybtnConnect(sender As Object, e As EventArgs) Handles btnConnect.Click

        Connect()

    End Sub

    Private Sub Disconnect(sender As Object, e As EventArgs) Handles btnDisconnect.Click
        ' A manual disconnect cancels any pending auto-reconnect, including the
        ' retry-during-run loop, so the plugin stays down until Connect is clicked
        intentionalDisconnect = True
        persistentReconnect = False
        If reconnectTimer IsNot Nothing Then reconnectTimer.Stop()

        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            DisposeClient()
            ToolStripStatusLabel1.Text = "Disconnected"
        Else
            ToolStripStatusLabel1.Text = "Error"
        End If
    End Sub

    Private Sub Client_Disconnect(sender As Object, e As EventArgs)
        If intentionalDisconnect Then
            ToolStripStatusLabel1.Text = "Disconnected"
            Return
        End If

        ToolStripStatusLabel1.Text = "Connection Lost"
        StartReconnectCycle()
    End Sub

    ' Decide how to keep retrying after an unexpected disconnect. While UCCNC is running
    ' a file (or once retry-during-run has begun) the connection is retried every minute
    ' until the broker is back, because giving up would leave the run without status
    ' publishing and dust collector commands. Otherwise the capped exponential backoff
    ' is used.
    Private Sub StartReconnectCycle()
        If persistentReconnect OrElse IsRunActive() Then
            persistentReconnect = True
            SchedulePersistentReconnect()
        ElseIf reconnectAttempts < MAX_RECONNECT_ATTEMPTS Then
            ScheduleReconnect()
        Else
            ToolStripStatusLabel1.Text = "Connection lost - max reconnect attempts reached"
        End If
    End Sub

    Private Sub ScheduleReconnect()
        reconnectAttempts += 1

        ' Exponential backoff: 1s, 2s, 4s, 8s, 16s, 32s, 64s, 128s, 256s, 512s
        Dim delayMs As Integer = BASE_RECONNECT_DELAY_MS * CInt(Math.Pow(2, reconnectAttempts - 1))

        ToolStripStatusLabel1.Text = $"Connection lost - reconnecting in {delayMs / 1000}s (attempt {reconnectAttempts}/{MAX_RECONNECT_ATTEMPTS})"
        RestartReconnectTimer(delayMs)
    End Sub

    ' Retries every minute until the broker comes back; used when the connection drops
    ' during a G-code run, where the capped backoff must not give up.
    Private Sub SchedulePersistentReconnect()
        ToolStripStatusLabel1.Text = $"Connection lost during run - retrying every {PERSISTENT_RECONNECT_INTERVAL_MS \ 1000}s until reconnected"
        RestartReconnectTimer(PERSISTENT_RECONNECT_INTERVAL_MS)
    End Sub

    ' Reuse a single timer; never stack timers if this is called repeatedly
    Private Sub RestartReconnectTimer(delayMs As Integer)
        If reconnectTimer Is Nothing Then
            reconnectTimer = New System.Windows.Forms.Timer()
            AddHandler reconnectTimer.Tick, AddressOf ReconnectTimer_Tick
        End If
        reconnectTimer.Stop()
        reconnectTimer.Interval = delayMs
        reconnectTimer.Start()
    End Sub

    ' True while UCCNC's RUN LED is on, i.e. a G-code file is running
    Private Function IsRunActive() As Boolean
        Try
            Return UC.GetLED(LED_RUN)
        Catch
            Return False
        End Try
    End Function

    Private Sub ReconnectTimer_Tick(sender As Object, e As EventArgs)
        reconnectTimer.Stop()

        Try
            Connect()
            If client IsNot Nothing AndAlso client.IsConnected() Then
                reconnectAttempts = 0 ' Reset on successful connection
                ToolStripStatusLabel1.Text = "Reconnected successfully"
            Else
                ' M2Mqtt only raises ConnectionClosed for connections that were actually
                ' established, so a failed attempt (broker down) must reschedule here or
                ' the retry loop would silently stop after a single try
                StartReconnectCycle()
            End If
        Catch ex As Exception
            ' Connect() handles its own errors; this guard keeps the retry loop alive
            LogError("Reconnection attempt failed", ex)
            StartReconnectCycle()
        End Try
    End Sub

    Private Const MAX_RECEIVED_MESSAGE_CHARS As Integer = 30000

    Private Sub Client_MqttMsgPublishReceived(ByVal sender As Object, ByVal e As MqttMsgPublishEventArgs)
        SyncLock receivedMessagesLock
            ReceivedMessages.AppendLine()
            ReceivedMessages.Append("[" + TimeOfDay.ToString("h:mm:ss tt") + "] Topic: " + e.Topic.ToString() + ", Len: " + e.Message.Length.ToString() + ", Qos: " + e.QosLevel.ToString())
            ReceivedMessages.AppendLine()
            ReceivedMessages.Append("Msg : " + Encoding.UTF8.GetString(e.Message))
            ReceivedMessages.AppendLine()
            ' Keep only the most recent messages so the log and the textbox don't grow without bound
            If ReceivedMessages.Length > MAX_RECEIVED_MESSAGE_CHARS Then
                ReceivedMessages.Remove(0, ReceivedMessages.Length - MAX_RECEIVED_MESSAGE_CHARS)
            End If
        End SyncLock

        SetText(GetMessageText())
    End Sub

    Private Function GetMessageText() As String
        SyncLock receivedMessagesLock
            Return ReceivedMessages.ToString()
        End SyncLock
    End Function

    Delegate Sub SetTextCallback(newString As String)
    Private Sub SetText(ByVal newString As String)
        ' Calling from another thread? -> Use delegate
        If Me.RichTextBox2.InvokeRequired Then
            Dim d As New SetTextCallback(AddressOf SetText)
            ' Execute delegate in the UI thread, pass args as an array
            Me.Invoke(d, New Object() {newString})
        Else ' Same thread, assign string to the textbox
            Me.RichTextBox2.Text = newString
        End If
    End Sub

    Private Sub Subscribe(sender As Object, e As EventArgs) Handles btnSubscribe.Click
        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            If (TextBox3.Text.Length <> 0) Then

                Try
                    Dim Topic() As String = {TextBox3.Text}
                    Dim Qos() As Byte = {SelectedQos(ComboBox6)}
                    client.Subscribe(Topic, Qos)
                    ' Remember it so it is re-applied after any reconnect (new client = lost subscription)
                    Subscriptions(TextBox3.Text) = Qos(0)
                    ToolStripStatusLabel1.Text = "Subscribe to " + "{" + TextBox3.Text + "}"

                Catch ex As Exception
                    ToolStripStatusLabel1.Text = "Subscribe error: " & ex.Message
                    LogError("Subscribe error", ex)
                End Try

            Else
                ToolStripStatusLabel1.Text = "Please enter a valid topic "
            End If

        Else
            ToolStripStatusLabel1.Text = "Disconnected !! subscription procedure is not valid"
        End If

    End Sub

    ' Re-sends every remembered subscription after a (re)connection. M2Mqtt ties
    ' subscriptions to the client instance and Connect() builds a new client every
    ' time, so without this the Subscribe tab silently stops receiving after any
    ' reconnect. Called from Connect()'s success path only (UI thread).
    Private Sub ResubscribeAll()
        If Subscriptions.Count = 0 Then Return

        Try
            Dim topics(Subscriptions.Count - 1) As String
            Dim qosLevels(Subscriptions.Count - 1) As Byte
            Dim i As Integer = 0
            For Each kvp As KeyValuePair(Of String, Byte) In Subscriptions
                topics(i) = kvp.Key
                qosLevels(i) = kvp.Value
                i += 1
            Next

            client.Subscribe(topics, qosLevels)
            LogInfo($"Re-subscribed to {Subscriptions.Count} topic(s) after connection")
        Catch ex As Exception
            ' A failed re-subscribe must not break the connection itself; log it so
            ' the user can press Subscribe again if needed
            LogError("Re-subscribe after connect failed", ex)
        End Try
    End Sub

    Private Sub Publish(sender As Object, e As EventArgs) Handles btnPublish.Click
        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            If (tbTestTopic.Text.Length <> 0) Then
                Try
                    Dim Qos As Byte = SelectedQos(cbQOS)
                    client.Publish(tbTestTopic.Text, Encoding.UTF8.GetBytes(rtbTestMessage.Text), Qos, False)
                    ToolStripStatusLabel1.Text = "Publish to " + "{" + tbTestTopic.Text + "}"
                Catch ex As Exception
                    ToolStripStatusLabel1.Text = "Publish error: " & ex.Message
                    LogError("Publish test error", ex)
                End Try

            Else

                ToolStripStatusLabel1.Text = "Please enter a valid topic "
            End If
        Else
            ToolStripStatusLabel1.Text = "Disconnected !! Publish procedure is not valid"
        End If

    End Sub

    Private Sub ClearTest(sender As Object, e As EventArgs) Handles btnDeleteTest.Click
        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            'If (tbMachineTopic.Text.Length <> 0) Then
            Try
                    Dim Qos As Byte = SelectedQos(cbQOS)
                    ' An empty payload with Retain=True is what actually removes a retained
                    ' message from the broker; Retain=False would only publish an empty
                    ' message and leave the retained value in place
                    client.Publish(tbTestTopic.Text, Encoding.UTF8.GetBytes(""), Qos, True)
                    ToolStripStatusLabel1.Text = "Cleared topic of " + "{" + tbTestTopic.Text + "}"
                Catch ex As Exception
                    ToolStripStatusLabel1.Text = "Clear topic error: " & ex.Message
                    LogError("Clear test topic error", ex)
                End Try

            'Else

            '    ToolStripStatusLabel1.Text = "Please enter a valid topic "
            'End If
        Else
        ToolStripStatusLabel1.Text = "Disconnected !! Publish procedure is not valid"
        End If

    End Sub

#Region "Discovery"

    Private Sub SetupDiscoveryForAll()

        If tbMachineTopic.Text.Trim() <> "" Then
            deviceName = tbMachineTopic.Text.Trim()
            My.Settings.MachineName = deviceName
            My.Settings.Save()
        End If

        If deviceName.Length = 0 Then
            ToolStripStatusLabel1.Text = "Set a machine name before publishing discovery"
            Return
        End If

        Dim entityList As New List(Of String) From {"estop_status", "limit_status", "run_status", "spindle_status", "run_time", "current_line", "percent_complete"}

        ' Add discovery entries for the enabled custom LED rows
        For n As Integer = 1 To 5
            If IsCustomLEDRowEnabled(n) AndAlso GetCustomLEDNumber(n) > 0 Then
                entityList.Add("led" & n & "_state")
            End If
        Next

        For Each entity In entityList
            PublishDiscoveryMessage(deviceName, entity, entity)
        Next

        ToolStripStatusLabel1.Text = $"Discovery published for {entityList.Count} entities as '{deviceName}'"

    End Sub

    Private Sub PublishDiscoveryMessage(devicename As String, entityname As String, entityIdentifier As String)
        ' Home Assistant MQTT Discovery topic format:
        ' <discovery_prefix>/<component>/[<node_id>/]<object_id>/config
        ' Default discovery prefix is "homeassistant"

        Dim uniqueId As String = devicename & "_" & entityIdentifier

        Dim discoveryTopic As String = "homeassistant/sensor/" & devicename & "/" & entityname & "/config"
        Dim stateTopic As String = devicename & "/" & entityname & "/state"

        ' Keep the payload minimal: the original author removed device_class and
        ' unit_of_measurement "based on testing", and re-adding them broke HA entity
        ' registration for current_line/percent_complete. Don't reintroduce them
        ' without verifying against a live Home Assistant first.
        Dim payload As New Dictionary(Of String, Object) From {
            {"name", entityname},
            {"unique_id", uniqueId},
            {"state_topic", stateTopic},
            {"icon", GetIcon(entityname)},
            {"device", New Dictionary(Of String, Object) From {
                {"identifiers", New String() {devicename}},
                {"name", devicename},
                {"manufacturer", "CraftyCNC"},
                {"model", "UC_MQTT"}
            }}
        }

        Dim jsonPayload As String = Newtonsoft.Json.JsonConvert.SerializeObject(payload)
        Dim payloadBytes As Byte() = Encoding.UTF8.GetBytes(jsonPayload)

        Try
            ' Publish the message with the RETAIN flag set to True
            client.Publish(discoveryTopic, payloadBytes, MqttMsgBase.QOS_LEVEL_AT_LEAST_ONCE, True)
            ToolStripStatusLabel1.Text = ($"Published discovery message to topic: {discoveryTopic}")
        Catch ex As Exception
            ' One failed entity must not abort the remaining ones
            ToolStripStatusLabel1.Text = $"Discovery publish failed for {entityname}: {ex.Message}"
            LogError($"Discovery publish error ({discoveryTopic})", ex)
        End Try

    End Sub

    ' Icon for a discovery entity; the mdi: prefix selects a Material Design Icons glyph in HA.
    Private Function GetIcon(entityname As String) As String
        Select Case entityname
            Case "estop_status"
                Return "mdi:alert-octagon"
            Case "limit_status"
                Return "mdi:arrow-collapse"
            Case "run_status"
                Return "mdi:play-circle"
            Case "spindle_status"
                Return "mdi:cog"
            Case "run_time"
                Return "mdi:timer"
            Case "current_line"
                Return "mdi:format-list-numbered"
            Case "percent_complete"
                Return "mdi:progress-check"
            Case Else
                Return "mdi:memory"
        End Select
    End Function


#End Region

    Private Sub Button5_Click(sender As Object, e As EventArgs) Handles btnClear.Click
        SyncLock receivedMessagesLock
            ReceivedMessages.Clear()
        End SyncLock
        RichTextBox2.Clear()
    End Sub

    Private Sub timerUpdate_Tick(sender As Object, e As EventArgs) Handles timerUpdate.Tick

        faultcheck()

    End Sub

    ' Consumes the run-start/end events and sends the dust collector commands.
    ' Runs always (independent of the publishing toggle) because the dust collector
    ' is a safety device: it must work even when status publishing is off.
    Private Sub DcTimer_Tick(sender As Object, e As EventArgs)
        Try
            If PluginMain.runstarted = True Then

                If cbDCOn.Checked Then
                    SendDCCommand(tbDCOnCmd.Text)
                End If

                ' If auto-reconnect had given up while idle, start retrying again now that a
                ' run is active and the connection matters (only when a disconnect was seen
                ' and no retry is currently pending)
                If (reconnectAttempts > 0 OrElse persistentReconnect) AndAlso
                   Not intentionalDisconnect AndAlso
                   (client Is Nothing OrElse Not client.IsConnected()) AndAlso
                   (reconnectTimer Is Nothing OrElse Not reconnectTimer.Enabled) Then
                    StartReconnectCycle()
                End If

                PluginMain.runstarted = False

            End If

            If PluginMain.filefinished = True Then

                If cbDCOff.Checked Then
                    SendDCCommand(tbDCOffCmd.Text)
                End If

                PluginMain.filefinished = False

            End If
        Catch ex As Exception
            ' The dust collector path must never crash the form
            LogError("DC watchdog error", ex)
        End Try
    End Sub

    ' Publishes the given command text to the dust collector topic.
    ' Used for both the start-of-run (ON) and end-of-run (OFF) commands.
    Private Sub SendDCCommand(ByVal command As String)

        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            Dim DCTopic As String = tbDCTopic.Text.Trim()
            If DCTopic.Length = 0 Then
                ToolStripStatusLabel1.Text = "Dust collector topic is empty - command not sent"
                Return
            End If

            If command Is Nothing Then command = ""
            command = command.Trim()
            If command.Length = 0 Then
                ToolStripStatusLabel1.Text = "Dust collector command is empty - not sent"
                Return
            End If

            Try
                Dim Qos As Byte = SelectedQos(cbQOS)
                client.Publish(DCTopic, Encoding.UTF8.GetBytes(command), Qos, False)
                ToolStripStatusLabel1.Text = "Publish to " + "{" + DCTopic + "}"
            Catch ex As Exception
                ' No modal dialog: this also runs automatically from timerUpdate_Tick
                ToolStripStatusLabel1.Text = "Dust collector command failed: " & ex.Message
                LogError("Dust collector command failed: " & command, ex)
            End Try

        Else
            ToolStripStatusLabel1.Text = "Disconnected !! Publish procedure is not valid"
        End If
    End Sub

    Private Sub SendMQTT(deviceName As String, entityName As String, payload As String)

        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            If (deviceName.Length <> 0 AndAlso entityName.Length <> 0) Then

                Dim messageTopic As String = deviceName & "/" & entityName & "/state"

                Try

                    Dim Qos As Byte = SelectedQos(cbQOS)
                    client.Publish(messageTopic, Encoding.UTF8.GetBytes(payload), Qos, False)
                    ' Don't update the status bar on every publish — faultcheck can fire
                    ' up to 12 publishes per tick and would saturate the UI with status updates
                Catch ex As Exception
                    ToolStripStatusLabel1.Text = "Error Sending Message"
                    LogError($"Publish error ({messageTopic})", ex)
                End Try

            Else

                ToolStripStatusLabel1.Text = "Please enter a valid topic "
            End If
        Else
            ToolStripStatusLabel1.Text = "Disconnected !! Publish procedure is not valid"
        End If

    End Sub

    ' Publishes "NA" to every state topic this plugin could have a value for, so
    ' Home Assistant and other listeners don't keep showing the last reading after
    ' UCCNC closes. Called from StopLoopAndDisconnect while the broker connection is
    ' still alive. Safe from a background thread: only reads control properties (no
    ' handle access) and publishes through the current client.
    Private Sub PublishBlankStates()
        If client Is Nothing OrElse Not client.IsConnected() Then Return

        Dim machine As String = deviceName
        If String.IsNullOrWhiteSpace(machine) Then Return

        Try
            If ChkBoxEstop.Checked Then SendMQTT(machine, "estop_status", "NA")
            If chkboxLimit.Checked Then SendMQTT(machine, "limit_status", "NA")
            If chkboxCycleDone.Checked Then SendMQTT(machine, "run_status", "NA")
            If chkboxSpindle.Checked Then SendMQTT(machine, "spindle_status", "NA")

            ' These three are always published while publishing is enabled
            SendMQTT(machine, "current_line", "NA")
            SendMQTT(machine, "percent_complete", "NA")
            SendMQTT(machine, "run_time", "NA")

            For n As Integer = 1 To 5
                If IsCustomLEDRowEnabled(n) AndAlso GetCustomLEDNumber(n) > 0 Then
                    SendMQTT(machine, "led" & n & "_state", "NA")
                End If
            Next

            LogInfo("Published blank (NA) states on shutdown")
        Catch ex As Exception
            ' Shutdown must never be blocked by a failed cleanup publish
            LogError("Blank-state publish on shutdown failed", ex)
        End Try
    End Sub

    ' Publishes the dust collector OFF command during shutdown so a collector left on
    ' by a run interrupted by the shutdown gets switched off. Gated by the "Dust
    ' collector OFF on shutdown" checkbox. Deliberately avoids touching UI controls
    ' (no status bar updates): this runs on a background thread while the form closes.
    Private Sub SendDCOffOnShutdown()
        If client Is Nothing OrElse Not client.IsConnected() Then Return

        Dim DCTopic As String = tbDCTopic.Text.Trim()
        If DCTopic.Length = 0 Then
            LogInfo("Dust collector topic is empty - shutdown OFF command not sent")
            Return
        End If

        Dim command As String = tbDCOffCmd.Text.Trim()
        If command.Length = 0 Then
            LogInfo("Dust collector OFF command is empty - not sent")
            Return
        End If

        Try
            client.Publish(DCTopic, Encoding.UTF8.GetBytes(command), SelectedQos(cbQOS), False)
            LogInfo("Published dust collector OFF command on shutdown")
        Catch ex As Exception
            LogError("Dust collector OFF on shutdown failed", ex)
        End Try
    End Sub

    Public Sub faultcheck()

        If ChkBoxEstop.Checked Then
            ' Report 'Estop' when either the reset signal (LED 25) or the estop signal (LED 36) is active.
            ' This works for machines where the reset line is momentary and drops when estop clears.
            ' If your machine's reset signal stays active during estop, you may see false 'Estop' reports
            ' after clearing — in that case, monitor only LED 36 via a custom LED row instead.
            Dim statusPayload As String = If(UC.GetLED(LED_RESET) Or UC.GetLED(LED_ESTOP), "Estop", "Cleared")
            SendMQTT(deviceName, "estop_status", statusPayload)
        End If

        If chkboxLimit.Checked Then
            Dim statusPayload As String
            If UC.GetLED(LED_HARD_LIMIT) Then
                statusPayload = "Hard Limit"
            ElseIf UC.GetLED(LED_SOFT_LIMIT) Then
                statusPayload = "Soft Limit"
            Else
                statusPayload = "Cleared"
            End If
            SendMQTT(deviceName, "limit_status", statusPayload)
        End If

        If chkboxCycleDone.Checked Then
            Dim statusPayload As String = If(UC.GetLED(LED_RUN), "Running", "Idle")
            SendMQTT(deviceName, "run_status", statusPayload)
        End If

        If chkboxSpindle.Checked Then
            Dim statusPayload As String = If(UC.GetLED(LED_SPINDLE_CW) Or UC.GetLED(LED_SPINDLE_CCW), "Running", "Idle")
            SendMQTT(deviceName, "spindle_status", statusPayload)
        End If

        Try
            SendMQTT(deviceName, "current_line", UC.Getcurrentgcodelinenumber.ToString)

            If UC.GetLED(LED_RUN) Then ' Check for Run state (same LED as run_status)
                Dim curline As Integer = Convert.ToInt32(UC.Getcurrentgcodelinenumber)
                Dim totallines As Integer = Convert.ToInt32(UC.Getfield(True, FIELD_TOTAL_LINES)) ' total object field from job status page

                If totallines <> 0 Then
                    SendMQTT(deviceName, "percent_complete", (curline / totallines * 100).ToString("F2"))
                Else
                    SendMQTT(deviceName, "percent_complete", "NA")
                End If
            Else
                SendMQTT(deviceName, "percent_complete", "NA")
            End If

        Catch ex As Exception
            LogError("Current line/percent complete error", ex)
        End Try

        Try
            SendMQTT(deviceName, "run_time", UC.Getfield(True, FIELD_RUN_TIME).ToString)
        Catch ex As Exception
            LogError("Run time error", ex)
        End Try

        CheckCustomLEDs()

    End Sub

    ' Publishes the configured message when one of the five user-defined LED rows
    ' reaches its trigger state (LED ON or LED OFF). Rows that are disabled, have no
    ' valid LED number selected, or have an empty message are skipped.
    Private Sub CheckCustomLEDs()
        For n As Integer = 1 To 5
            Try
                If Not IsCustomLEDRowEnabled(n) Then Continue For

                Dim ledNum As Integer = GetCustomLEDNumber(n)
                If ledNum = 0 Then Continue For

                Dim msg As String = GetCustomLEDMessage(n).Trim()
                If msg.Length = 0 Then Continue For

                Dim ledOn As Boolean = UC.GetLED(ledNum)
                ' LEDState(n): True = trigger on LED ON, False = trigger on LED OFF
                If ledOn = LEDState(n) Then
                    SendMQTT(deviceName, "led" & n & "_state", msg)
                End If
            Catch ex As Exception
                LogError($"Custom LED row {n} error", ex)
            End Try
        Next
    End Sub

    ' Row 1-5 accessor helpers over the typed control arrays (indexed 0-4).
    Private Function IsCustomLEDRowEnabled(n As Integer) As Boolean
        Dim cb As CheckBox = LEDRowEnableChecks(n - 1)
        Return cb IsNot Nothing AndAlso cb.Checked
    End Function

    Private Function GetCustomLEDMessage(n As Integer) As String
        Dim tb As TextBox = LEDRowMessageBoxes(n - 1)
        If tb Is Nothing Then Return ""
        Return tb.Text
    End Function

    ' Returns the configured UCCNC LED number, or 0 when no valid number is selected.
    ' The dropdown's first item is the "LED number" placeholder, so anything that is
    ' not a number (including the placeholder and the "161 - 211" range entry) is invalid.
    Private Function GetCustomLEDNumber(n As Integer) As Integer
        Dim ledNum As Integer
        Dim cb As ComboBox = LEDRowNumberCombos(n - 1)
        If cb IsNot Nothing AndAlso Integer.TryParse(cb.Text, ledNum) AndAlso ledNum > 0 Then
            Return ledNum
        End If
        Return 0
    End Function

#End Region

#Region "TextBoxes & Form stuff"


#End Region

#Region "Buttons"

    Private Sub btnSaveSettings_Click(sender As Object, e As EventArgs) Handles btnSaveSettings.Click
        formsave()
    End Sub

#End Region

#Region "Checkbox toggles"

    Private Sub button4_Click(sender As Object, e As EventArgs) Handles btnLEDHelp.Click
        linkLabel1.LinkVisited = True
        System.Diagnostics.Process.Start(Application.StartupPath & "\documentation\LEDs_by_number.htm")
    End Sub

    Private Sub CheckBox6_CheckedChanged(sender As Object, e As EventArgs) Handles chkboxLED1.CheckedChanged

        If Me.chkboxLED1.Checked = True Then
            Me.chkboxLED1.Text = "LED ON"
            Me.chkboxLED1.BackColor = Color.PaleGreen
            LEDState(1) = True
        Else
            Me.chkboxLED1.Text = "LED OFF"
            Me.chkboxLED1.BackColor = Color.PaleVioletRed
            LEDState(1) = False
        End If

    End Sub

    Private Sub chkboxLED2_CheckedChanged(sender As Object, e As EventArgs) Handles chkboxLED2.CheckedChanged

        If Me.chkboxLED2.Checked = True Then
            Me.chkboxLED2.Text = "LED ON"
            Me.chkboxLED2.BackColor = Color.PaleGreen
            LEDState(2) = True
        Else
            Me.chkboxLED2.Text = "LED OFF"
            Me.chkboxLED2.BackColor = Color.PaleVioletRed
            LEDState(2) = False
        End If

    End Sub

    Private Sub chkboxLED3_CheckedChanged(sender As Object, e As EventArgs) Handles chkboxLED3.CheckedChanged

        If Me.chkboxLED3.Checked = True Then
            Me.chkboxLED3.Text = "LED ON"
            Me.chkboxLED3.BackColor = Color.PaleGreen
            LEDState(3) = True
        Else
            Me.chkboxLED3.Text = "LED OFF"
            Me.chkboxLED3.BackColor = Color.PaleVioletRed
            LEDState(3) = False
        End If
    End Sub

    Private Sub chkboxLED4_CheckedChanged(sender As Object, e As EventArgs) Handles chkboxLED4.CheckedChanged
        If Me.chkboxLED4.Checked = True Then
            Me.chkboxLED4.Text = "LED ON"
            Me.chkboxLED4.BackColor = Color.PaleGreen
            LEDState(4) = True
        Else
            Me.chkboxLED4.Text = "LED OFF"
            Me.chkboxLED4.BackColor = Color.PaleVioletRed
            LEDState(4) = False
        End If
    End Sub

    Private Sub chkboxLED5_CheckedChanged(sender As Object, e As EventArgs) Handles chkboxLED5.CheckedChanged
        If Me.chkboxLED5.Checked = True Then
            Me.chkboxLED5.Text = "LED ON"
            Me.chkboxLED5.BackColor = Color.PaleGreen
            LEDState(5) = True
        Else
            Me.chkboxLED5.Text = "LED OFF"
            Me.chkboxLED5.BackColor = Color.PaleVioletRed
            LEDState(5) = False
        End If
    End Sub

    Private Sub CheckBox1_CheckedChanged(sender As Object, e As EventArgs) Handles CheckBox1.CheckedChanged
        If Not CheckBox1.Checked Then
            comboBox1.Enabled = False
            chkboxLED1.Enabled = False
        Else
            comboBox1.Enabled = True
            chkboxLED1.Enabled = True
        End If
    End Sub

    Private Sub CheckBox2_CheckedChanged(sender As Object, e As EventArgs) Handles CheckBox2.CheckedChanged
        If Not CheckBox2.Checked Then
            ComboBox2.Enabled = False
            chkboxLED2.Enabled = False
        Else
            ComboBox2.Enabled = True
            chkboxLED2.Enabled = True
        End If
    End Sub

    Private Sub CheckBox3_CheckedChanged(sender As Object, e As EventArgs) Handles CheckBox3.CheckedChanged
        If Not CheckBox3.Checked Then
            ComboBox3.Enabled = False
            chkboxLED3.Enabled = False
        Else
            ComboBox3.Enabled = True
            chkboxLED3.Enabled = True
        End If
    End Sub

    Private Sub CheckBox4_CheckedChanged(sender As Object, e As EventArgs) Handles CheckBox4.CheckedChanged
        If Not CheckBox4.Checked Then
            ComboBox4.Enabled = False
            chkboxLED4.Enabled = False
        Else
            ComboBox4.Enabled = True
            chkboxLED4.Enabled = True
        End If
    End Sub

    Private Sub CheckBox5_CheckedChanged(sender As Object, e As EventArgs) Handles CheckBox5.CheckedChanged
        If Not CheckBox5.Checked Then
            ComboBox5.Enabled = False
            chkboxLED5.Enabled = False
        Else
            ComboBox5.Enabled = True
            chkboxLED5.Enabled = True
        End If
    End Sub
#End Region

#Region "Toggle publishing active"

    Private Sub NotifyIcon1_MouseDoubleClick(sender As Object, e As MouseEventArgs) Handles NotifyIcon1.MouseDoubleClick

        toggleEnable()

    End Sub

    Private Sub Enable(sender As Object, e As EventArgs) Handles btnEngableToggle.Click
        toggleEnable()
    End Sub

    Private Sub toggleEnable()
        If publishingEnabled = True Then
            DisablePublishing()
        Else
            EnablePublishing()
        End If
    End Sub

    Sub DisablePublishing()
        publishingEnabled = False

        NotifyIcon1.BalloonTipTitle = "UC MQTT - Disabled"
        NotifyIcon1.BalloonTipText = "Disabling status publishing"
        NotifyIcon1.Text = "UC MQTT Disabling"
        NotifyIcon1.ShowBalloonTip(5000)
        NotifyIcon1.Icon = My.Resources.Red

        btnEngableToggle.Text = "Click to enable"
        btnEngableToggle.BackColor = Color.PaleVioletRed

        timerUpdate.Enabled = False

    End Sub

    Sub EnablePublishing()
        Try
            If (Me.deviceName.Length <> 0 AndAlso client IsNot Nothing AndAlso client.IsConnected()) Then
                publishingEnabled = True
                NotifyIcon1.BalloonTipTitle = "UC MQTT - Enabled"
                NotifyIcon1.BalloonTipText = "Enabling status publishing"
                NotifyIcon1.Text = "UC MQTT Enabled"
                NotifyIcon1.ShowBalloonTip(5000)
                NotifyIcon1.Icon = My.Resources.Green

                btnEngableToggle.Text = "Click to disable"
                btnEngableToggle.BackColor = Color.PaleGreen

                timerUpdate.Interval = CInt(nudUpdateRate.Value * 1000)
                timerUpdate.Enabled = True
            Else
                ToolStripStatusLabel1.Text = "Need to setup Device Name and Connect to MQTT Server first"
            End If

        Catch ex As Exception
            ' No modal dialog: EnablePublishing also runs from form load (autoEnable)
            LogError("EnablePublishing error", ex)
            ToolStripStatusLabel1.Text = "Enable error: " & ex.Message
        End Try
    End Sub

#End Region

    Public Sub formsave()

        Try
            Dim xmlpath As String = Application.StartupPath & "\plugins\UC MQTT.xml"
            Dim serializer As New FormSerialisor

            serializer.Serialise(Me, xmlpath)

        Catch ex As Exception
            ToolStripStatusLabel1.Text = "Error saving settings to XML file"
            LogError("XML settings save error", ex)
        End Try

        My.Settings.MachineName = tbMachineTopic.Text
        ' Keep the publishing topic prefix in sync so status topics follow a machine rename
        deviceName = tbMachineTopic.Text.Trim()
        My.Settings.Broker = tbBroker.Text
        My.Settings.Port = tbPort.Text
        My.Settings.autoConnect = cbAutoConnect.Checked
        My.Settings.autoEnable = chkboxAutoEnable.Checked
        My.Settings.dcOffEnabled = cbDCOff.Checked
        My.Settings.dcShutdownOffEnabled = cbDCShutdownOff.Checked
        My.Settings.dcTopic = tbDCTopic.Text
        My.Settings.dcOnEnabled = cbDCOn.Checked
        My.Settings.dcOnCmd = tbDCOnCmd.Text
        My.Settings.dcOffCmd = tbDCOffCmd.Text
        My.Settings.useLogin = cbUseLogin.Checked
        My.Settings.MqttUser = tbUser.Text
        My.Settings.MqttPassword = ProtectPassword(tbPassword.Text)

        My.Settings.Save()
        ToolStripStatusLabel1.Text = ("Settings Saved")
    End Sub

    Private Sub ExitToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles ExitToolStripMenuItem.Click
        Me.Close()
    End Sub

    Private Sub ShowPluginToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles ShowPluginToolStripMenuItem.Click
        Me.Show()
        Me.WindowState = FormWindowState.Normal
        Me.ShowInTaskbar = True
    End Sub

    Private Sub EnableToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles EnableToolStripMenuItem.Click
        EnablePublishing()
    End Sub

    Private Sub DisableToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles DisableToolStripMenuItem.Click
        DisablePublishing()
    End Sub

    Private Sub PluginForm_Resize(sender As Object, e As EventArgs) Handles MyBase.Resize
        If (Me.WindowState = FormWindowState.Minimized) Then
            NotifyIcon1.Visible = True
            Me.Hide()
        End If

    End Sub

    Private Sub AutoEnableToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles AutoEnableToolStripMenuItem.Click
        If chkboxAutoEnable.Checked Then
            chkboxAutoEnable.Checked = False
            AutoEnableToolStripMenuItem.Checked = False

        Else
            chkboxAutoEnable.Checked = True
            AutoEnableToolStripMenuItem.Checked = True

        End If
    End Sub

    Private Sub nudUpdateRate_ValueChanged(sender As Object, e As EventArgs) Handles nudUpdateRate.ValueChanged
        timerUpdate.Interval = CInt(nudUpdateRate.Value * 1000)
    End Sub

    Private Sub Button1_Click(sender As Object, e As EventArgs) Handles Button1.Click
        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            SetupDiscoveryForAll()

        Else
            MessageBox.Show("Connect to MQTT server first.")
        End If

    End Sub

    Private Sub Button2_Click(sender As Object, e As EventArgs) Handles Button2.Click
        SendDCCommand(tbDCOffCmd.Text)
    End Sub

    Private Sub btnDCTestOn_Click(sender As Object, e As EventArgs) Handles btnDCTestOn.Click
        SendDCCommand(tbDCOnCmd.Text)
    End Sub

End Class


Public Class FormSerialisor
    Sub Serialise(ByVal c As Control, ByVal XmlFileName As String)
        ' Using ensures the writer is closed even if writing throws, so a failed
        ' save can't leave a leaked handle or a half-written file behind
        Using xmlSerialisedForm As New XmlTextWriter(XmlFileName, System.Text.Encoding.UTF8)
            xmlSerialisedForm.Formatting = Formatting.Indented
            xmlSerialisedForm.WriteStartDocument()
            xmlSerialisedForm.WriteStartElement("ChildForm")
            AddChildControls(xmlSerialisedForm, c)
            xmlSerialisedForm.WriteEndElement()
            xmlSerialisedForm.WriteEndDocument()
            xmlSerialisedForm.Flush()
        End Using
    End Sub

    Private Sub AddChildControls(ByVal xmlSerialisedForm As XmlTextWriter, ByVal c As Control)
        For Each childCtrl As Control In c.Controls
            If CStr(childCtrl.Tag) <> "ignore" Then

                If Not (TypeOf childCtrl Is Label) Then
                    xmlSerialisedForm.WriteStartElement("Control")
                    xmlSerialisedForm.WriteAttributeString("Type", childCtrl.[GetType]().ToString())
                    xmlSerialisedForm.WriteAttributeString("Name", childCtrl.Name)

                    If TypeOf childCtrl Is TextBox Then
                        xmlSerialisedForm.WriteElementString("Text", (CType(childCtrl, TextBox)).Text)

                    ElseIf TypeOf childCtrl Is ComboBox Then
                        xmlSerialisedForm.WriteElementString("Text", (CType(childCtrl, ComboBox)).Text)
                        xmlSerialisedForm.WriteElementString("SelectedIndex", (CType(childCtrl, ComboBox)).SelectedIndex.ToString())
                    ElseIf TypeOf childCtrl Is ListBox Then
                        Dim lst As ListBox = CType(childCtrl, ListBox)

                        If lst.SelectedIndex = -1 Then
                            xmlSerialisedForm.WriteElementString("SelectedIndex", "-1")
                        Else

                            For i As Integer = 0 To lst.SelectedIndices.Count - 1
                                xmlSerialisedForm.WriteElementString("SelectedIndex", (lst.SelectedIndices(i).ToString()))
                            Next
                        End If
                    ElseIf TypeOf childCtrl Is CheckBox Then
                        xmlSerialisedForm.WriteElementString("Checked", (CType(childCtrl, CheckBox)).Checked.ToString())
                    ElseIf TypeOf childCtrl Is NumericUpDown Then
                        xmlSerialisedForm.WriteElementString("Value", (CType(childCtrl, NumericUpDown)).Value.ToString())
                    ElseIf TypeOf childCtrl Is RadioButton Then
                        xmlSerialisedForm.WriteElementString("Checked", (CType(childCtrl, RadioButton)).Checked.ToString())
                    End If

                    Dim visible As Boolean = CBool(GetType(Control).GetMethod("GetState", BindingFlags.Instance Or BindingFlags.NonPublic).Invoke(childCtrl, New Object() {2}))
                    xmlSerialisedForm.WriteElementString("Visible", visible.ToString())

                    If childCtrl.HasChildren Then
                        If Not TypeOf childCtrl Is NumericUpDown Then
                            If TypeOf childCtrl Is SplitContainer Then
                                AddChildControls(xmlSerialisedForm, (CType(childCtrl, SplitContainer)).Panel1)
                                AddChildControls(xmlSerialisedForm, (CType(childCtrl, SplitContainer)).Panel2)
                            Else
                                AddChildControls(xmlSerialisedForm, childCtrl)
                            End If
                        End If
                    End If

                    xmlSerialisedForm.WriteEndElement()
                End If
            End If

        Next
    End Sub

    Sub Deserialise(ByVal c As Control, ByVal XmlFileName As String)
        If File.Exists(XmlFileName) Then
            Dim xmlSerialisedForm As XmlDocument = New XmlDocument()
            xmlSerialisedForm.Load(XmlFileName)
            Dim topLevel As XmlNode = xmlSerialisedForm.ChildNodes(1)

            For Each n As XmlNode In topLevel.ChildNodes
                Try
                    SetControlProperties(CType(c, Control), n)
                Catch ex As Exception
                    ' Log deserialization errors but don't crash
                    LogWriter.ErrorEntry("Deserialise", ex)
                End Try
            Next
        End If
    End Sub

    Private Sub SetControlProperties(ByVal currentCtrl As Control, ByVal n As XmlNode)
        Dim controlName As String = n.Attributes("Name").Value
        Dim controlType As String = n.Attributes("Type").Value
        Dim ctrl As Control() = currentCtrl.Controls.Find(controlName, True)

        If ctrl.Length = 0 Then
            ' Log instead of showing a dialog: this runs during form Load,
            ' and a corrupt XML file would otherwise pop modal dialogs at startup
            LogDeserialiseWarning($"Can't find control: {controlName}")
        Else
            Dim ctrlToSet As Control = GetImmediateChildControl(ctrl, currentCtrl)

            If ctrlToSet IsNot Nothing Then

                If ctrlToSet.[GetType]().ToString() = controlType Then

                    Select Case controlType
                        Case "System.Windows.Forms.TextBox"
                            CType(ctrlToSet, System.Windows.Forms.TextBox).Text = n("Text").InnerText
                        Case "System.Windows.Forms.ComboBox"
                            CType(ctrlToSet, System.Windows.Forms.ComboBox).Text = n("Text").InnerText
                        Case "System.Windows.Forms.ListBox"
                            Dim lst As ListBox = CType(ctrlToSet, ListBox)
                            Dim xnlSelectedIndex As XmlNodeList = n.SelectNodes("SelectedIndex")

                            For i As Integer = 0 To xnlSelectedIndex.Count - 1
                                lst.SelectedIndex = Convert.ToInt32(xnlSelectedIndex(i).InnerText)
                            Next

                        Case "System.Windows.Forms.CheckBox"
                            CType(ctrlToSet, System.Windows.Forms.CheckBox).Checked = Convert.ToBoolean(n("Checked").InnerText)
                        Case "System.Windows.Forms.NumericUpDown"
                            CType(ctrlToSet, System.Windows.Forms.NumericUpDown).Value = Convert.ToDecimal(n("Value").InnerText)
                        Case "System.Windows.Forms.RadioButton"
                            CType(ctrlToSet, System.Windows.Forms.RadioButton).Checked = Convert.ToBoolean(n("Checked").InnerText)
                    End Select

                    ctrlToSet.Visible = Convert.ToBoolean(n("Visible").InnerText)

                    If n.HasChildNodes AndAlso ctrlToSet.HasChildren Then
                        Dim xnlControls As XmlNodeList = n.SelectNodes("Control")

                        For Each n2 As XmlNode In xnlControls
                            SetControlProperties(ctrlToSet, n2)
                        Next
                    End If
                Else
                    LogDeserialiseWarning($"Wrong type for control {controlName}: expected {controlType}, got {ctrlToSet.GetType().ToString()}")
                End If
            Else
                LogDeserialiseWarning($"Can't find immediate child control for {controlName}")
            End If
        End If
    End Sub

    Private Sub LogDeserialiseWarning(message As String)
        LogWriter.ErrorEntry("Deserialise", message)
    End Sub

    Private Function GetImmediateChildControl(ByVal ctrl As Control(), ByVal currentCtrl As Control) As Control
        Dim c As Control = Nothing

        For i As Integer = 0 To ctrl.Length - 1

            If ctrl(i).Parent Is Nothing Then Continue For

            If (ctrl(i).Parent.Name = currentCtrl.Name) OrElse (TypeOf currentCtrl Is SplitContainer AndAlso ctrl(i).Parent.Parent IsNot Nothing AndAlso ctrl(i).Parent.Parent.Name = currentCtrl.Name) Then
                c = ctrl(i)
                Exit For
            End If
        Next

        Return c
    End Function
End Class

Public Class LogWriter
    ' All log writes go through here so the rotation cap cannot be bypassed.
    ' Never throws: logging must not crash the plugin.
    Private Shared logLock As New Object()
    Private Const LOG_MAX_BYTES As Long = 2 * 1024 * 1024

    Private Shared Sub Append(fileName As String, entry As String)
        Try
            If String.IsNullOrEmpty(entry) Then Return
            SyncLock logLock
                Dim logPath As String = Application.StartupPath & "\" & fileName
                If File.Exists(logPath) Then
                    If New FileInfo(logPath).Length > LOG_MAX_BYTES Then
                        Dim backupPath As String = logPath & ".1"
                        If File.Exists(backupPath) Then File.Delete(backupPath)
                        File.Move(logPath, backupPath)
                    End If
                End If
                File.AppendAllText(logPath, entry)
            End SyncLock
        Catch
            ' If logging fails, don't crash the plugin
        End Try
    End Sub

    Public Shared Sub ErrorEntry(context As String, ex As Exception)
        Append("UC_MQTT_error.log", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{context}] {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}{Environment.NewLine}{Environment.NewLine}")
    End Sub

    Public Shared Sub ErrorEntry(context As String, message As String)
        Append("UC_MQTT_error.log", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{context}] {message}{Environment.NewLine}")
    End Sub

    Public Shared Sub InfoEntry(message As String)
        Append("UC_MQTT_info.log", $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}")
    End Sub
End Class