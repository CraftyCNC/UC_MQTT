Option Explicit Off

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

    Friend uccncplugin

    Public UC As Plugininterface.Entry
    Dim PluginMain As UCCNCplugin
    Dim MustClose As Boolean = False

    'Dim IsMovingFlag As Boolean = False ' Add 4-6-19, test threading
    'Dim abortflag As Boolean = False

    'Dim t As New Thread(AddressOf Me.BackgroundProcess)
    'Dim thrMyProc As New Thread(Sub() MyProbeGridThread())
    'Dim thrMyProc As Thread
    Public enablemail As Boolean
    Public LEDState(0 To 5) As Boolean

    ' message elements
    Private mMailServer As String
    Private mTo As String
    Private mFrom As String
    Private mMsg As String
    Private mSubject As String

    Private goingtoclose As Boolean = False
    Private closeDialogResult As DialogResult

    Dim client As MqttClient
    Dim ReceivedMessages As StringBuilder = New StringBuilder(4096)
    Dim receivedMessagesLock As New Object() ' Thread safety for Msg StringBuilder

    Dim deviceName As String = My.Settings.MachineName
    Dim sensorName As String
    Dim statusPayload As String

    ' Reconnection state
    Private reconnectTimer As System.Windows.Forms.Timer
    Private reconnectAttempts As Integer = 0
    Private Const MAX_RECONNECT_ATTEMPTS As Integer = 10
    Private Const BASE_RECONNECT_DELAY_MS As Integer = 1000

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
    End Sub

    Private Sub PluginForm_Load(sender As System.Object, e As System.EventArgs) Handles MyBase.Load

        '================Tool Tray Icon
        NotifyIcon1.BalloonTipIcon = ToolTipIcon.Info
        NotifyIcon1.BalloonTipText = "UC_MQTT"
        NotifyIcon1.BalloonTipTitle = "UC MQTT is running"
        NotifyIcon1.ShowBalloonTip(2000)

        btnEngableToggle.Text = "Click to enable"
        btnEngableToggle.BackColor = Color.PaleVioletRed
        '====================

        '=====================

        enablemail = False

        '======= over-ride by loading saved settings
        Try
            Dim xmlpath As String = Application.StartupPath & "\plugins\UC MQTT.xml"

            Dim serializer As New FormSerialisor
            serializer.Deserialise(Me, xmlpath)
        Catch ex As Exception
            MsgBox("Error loading saved settings from XML file.")
        End Try

        tbBroker.Text = My.Settings.Broker
        tbMachineTopic.Text = My.Settings.MachineName
        tbPort.Text = My.Settings.Port
        cbAutoConnect.Checked = My.Settings.autoConnect
        chkboxAutoEnable.Checked = My.Settings.autoEnable
        cbDCOff.Checked = My.Settings.dcOffEnabled
        tbDCTopic.Text = My.Settings.dcTopic
        cbUseLogin.Checked = My.Settings.useLogin
        tbUser.Text = My.Settings.MqttUser
        tbPassword.Text = UnprotectPassword(My.Settings.MqttPassword)
        SetupToolTips()
        tbUser.Enabled = cbUseLogin.Checked
        tbPassword.Enabled = cbUseLogin.Checked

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
                ' btnConnect.PerformClick()
                cbAutoConnect.Checked = True
                Connect()
            Catch ex As Exception

            End Try
        End If

        If My.Settings.autoEnable = True Then
            AutoEnableToolStripMenuItem.Checked = True
            chkboxAutoEnable.Checked = True

            Doenablemail()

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

        ' Stop the Loop event to update the GUI
        PluginMain.LoopStop = True
        ' Wait until the loop exited, but never hang forever
        Dim sw As Stopwatch = Stopwatch.StartNew()
        While PluginMain.LoopWorking AndAlso sw.ElapsedMilliseconds < 1000
            Thread.Sleep(10)
        End While

        ' Disconnect from the broker without blocking on an unresponsive one
        Dim c As MqttClient = client
        If c IsNot Nothing Then
            RemoveHandler c.ConnectionClosed, AddressOf Client_Disconnect
            Try
                If c.IsConnected Then
                    Dim t As New Thread(Sub()
                                            Try
                                                c.Disconnect()
                                            Catch
                                            End Try
                                        End Sub)
                    t.IsBackground = True
                    t.Start()
                    t.Join(2000)
                End If
            Catch
            End Try
        End If
    End Sub

    Public Function fn(ByRef val As Double)
        Return String.Format("{0:F4}", val)
        'Return String.Format("f6", val)
    End Function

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
            'Setup the port
            client = New MqttClient(tbBroker.Text, BrokerPort, False, Nothing, Nothing, MqttSslProtocols.None)

            Dim clientId As String = Guid.NewGuid().ToString()

            AddHandler client.MqttMsgPublishReceived, AddressOf Client_MqttMsgPublishReceived
            AddHandler client.ConnectionClosed, AddressOf Client_Disconnect

            If cbUseLogin.Checked AndAlso tbUser.Text.Length <> 0 Then
                client.Connect(clientId, tbUser.Text, tbPassword.Text)
            Else
                ' Anonymous connection
                client.Connect(clientId)
            End If

            If client.IsConnected Then
                ToolStripStatusLabel1.Text = "Connected to " + "'" + tbBroker.Text + "'"
                reconnectAttempts = 0 ' Reset reconnect counter on successful connection
                LogInfo($"Connected to broker {tbBroker.Text}:{BrokerPort}")
            Else
                ToolStripStatusLabel1.Text = "Disconnected"
                LogError("Connection failed", New Exception("Client not connected after Connect() call"))
            End If

        Catch ex As Exception
            ToolStripStatusLabel1.Text = "Error"
            MsgBox(ex.Message(), MsgBoxStyle.Critical)
            LogError("MQTT connection error", ex)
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

    ' Log errors to a file for debugging
    Private Sub LogError(context As String, ex As Exception)
        Try
            Dim logPath As String = Application.StartupPath & "\UC_MQTT_error.log"
            Dim logEntry As String = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{context}] {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}{Environment.NewLine}{Environment.NewLine}"
            System.IO.File.AppendAllText(logPath, logEntry)
        Catch
            ' If logging fails, don't crash the plugin
        End Try
    End Sub

    ' Log general info messages
    Private Sub LogInfo(message As String)
        Try
            Dim logPath As String = Application.StartupPath & "\UC_MQTT_info.log"
            Dim logEntry As String = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}"
            System.IO.File.AppendAllText(logPath, logEntry)
        Catch
            ' If logging fails, don't crash the plugin
        End Try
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
        Tip("When checked, the plugin publishes OFF to the topic at right when a G-code run finishes (RUN LED drops)." & vbCrLf &
            "Uncheck it if you do not want the dust collector command sent. Only sent while connected and Enabled.", cbDCOff)
        Tip("Topic that receives the dust collector OFF command, for example DustCollector. Payload is the text OFF.", lblDCTopic, tbDCTopic)
        Tip("Sends the dust collector OFF command right now (even if the end-of-run option is unchecked) to test your wiring/automation.", Button2)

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
        Tip("Subscribe to the topic. Received messages are listed below.", btnSubscribe)
        Tip("Clear the received-messages box.", btnClear)
        Tip("Messages received on subscribed topics appear here.", Label12, RichTextBox2)

        ' ---- Enable / save
        Tip("Turns status publishing on or off. Needs a broker connection. Also toggled by double-clicking the tray icon.", btnEngableToggle)
        Tip("When checked, status publishing is enabled automatically at startup (after connecting).", chkboxAutoEnable)
        Tip("Saves all settings on this plugin (connection, topics, event selections and messages).", btnSaveSettings)

        ' ---- Message Setup tab
        Tip("Publishes the UCCNC E-stop / Reset state as <machine>/estop_status/state (Estop or Cleared).", ChkBoxEstop)
        Tip("Publishes limit state as <machine>/limit_status/state (Hard Limit, Soft Limit or Cleared).", chkboxLimit)
        Tip("Publishes run state as <machine>/run_status/state (Running or Idle) and enables the end-of-run trigger.", chkboxCycleDone)
        Tip("Publishes spindle state as <machine>/spindle_status/state (Running when spindle CW or CCW is on, otherwise Idle).", chkboxSpindle)
        Tip("Seconds. Sets how often status is published, and how long the cycle must be running (or stopped) before a start/stop is recognised." & vbCrLf &
            "Larger values filter out very short runs.", Label9, nudUpdateRate)
        Tip("Opens the help file listing UCCNC LED numbers you can monitor.", btnLEDHelp)

        For i As Integer = 1 To 5
            Dim n As Integer = i
            Tip("Enable monitoring of this user-defined UCCNC LED.", FindCtl("CheckBox" & n))
            Tip("UCCNC LED number to monitor for this row. See the LED codes help file.", FindCtl("comboBox" & n))
            Tip("Click to choose which LED state (ON or OFF) counts as the trigger for this row.", FindCtl("chkboxLED" & n))
            Tip("Message text to send when this LED reaches the selected state.", FindCtl("txtboxLED" & n & "Msg"))
        Next
    End Sub

    Private Function FindCtl(name As String) As Control
        Dim found() As Control = Me.Controls.Find(name, True)
        If found.Length > 0 Then Return found(0)
        Return Nothing
    End Function

#End Region

    Private Sub mybtnConnect(sender As Object, e As EventArgs) Handles btnConnect.Click

        Connect()

    End Sub

    Private Sub Disconnect(sender As Object, e As EventArgs) Handles btnDisconnect.Click
        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            client.Disconnect()
        Else
            ToolStripStatusLabel1.Text = "Error"
        End If
    End Sub
    Private Sub Client_Disconnect(sender As Object, e As EventArgs)
        ToolStripStatusLabel1.Text = "Connection Lost"
        
        ' Attempt to reconnect if not already trying
        If reconnectAttempts < MAX_RECONNECT_ATTEMPTS Then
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
        
        reconnectTimer = New System.Windows.Forms.Timer()
        reconnectTimer.Interval = delayMs
        AddHandler reconnectTimer.Tick, AddressOf ReconnectTimer_Tick
        reconnectTimer.Start()
    End Sub

    Private Sub ReconnectTimer_Tick(sender As Object, e As EventArgs)
        reconnectTimer.Stop()
        reconnectTimer.Dispose()
        reconnectTimer = Nothing
        
        Try
            Connect()
            If client IsNot Nothing AndAlso client.IsConnected() Then
                reconnectAttempts = 0 ' Reset on successful connection
                ToolStripStatusLabel1.Text = "Reconnected successfully"
            End If
        Catch ex As Exception
            ' Connection failed, will be rescheduled by Client_Disconnect if needed
            LogError("Reconnection attempt failed", ex)
        End Try
    End Sub

    Private Sub Client_MqttMsgPublishReceived(ByVal sender As Object, ByVal e As MqttMsgPublishEventArgs)
        SyncLock receivedMessagesLock
            ReceivedMessages.AppendLine()
            ReceivedMessages.Append("[" + TimeOfDay.ToString("h:mm:ss tt") + "] Topic: " + e.Topic.ToString() + ", Len: " + e.Message.Length.ToString() + ", Qos: " + e.QosLevel.ToString())
            ReceivedMessages.AppendLine()
            ReceivedMessages.Append("Msg : " + Encoding.Default.GetString(e.Message))
            ReceivedMessages.AppendLine()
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
                    ToolStripStatusLabel1.Text = "Subscribe to " + "{" + TextBox3.Text + "}"

                Catch ex As Exception
                    ToolStripStatusLabel1.Text = "Error"
                    LogError("Subscribe error", ex)
                    MsgBox(ex.Message, MsgBoxStyle.Critical)

                End Try

            Else
                ToolStripStatusLabel1.Text = "Please enter a valid topic "
            End If

        Else
            ToolStripStatusLabel1.Text = "Disconnected !! subscription procedure is not valid"
        End If

    End Sub

    Private Sub Publish(sender As Object, e As EventArgs) Handles btnPublish.Click
        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            If (tbTestTopic.Text.Length <> 0) Then
                Try
                    Dim Qos As Byte = SelectedQos(cbQOS)
                    client.Publish(tbTestTopic.Text, Encoding.Default.GetBytes(rtbTestMessage.Text), Qos, False)
                    ToolStripStatusLabel1.Text = "Publish to " + "{" + tbTestTopic.Text + "}"
                Catch ex As Exception
                    ToolStripStatusLabel1.Text = "Error"
                    LogError("Publish test error", ex)
                    MsgBox(ex.Message, MsgBoxStyle.Critical)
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
                    client.Publish(tbTestTopic.Text, Encoding.Default.GetBytes(""), Qos, False)
                    ToolStripStatusLabel1.Text = "Cleared topic of " + "{" + tbTestTopic.Text + "}"
                Catch ex As Exception
                    ToolStripStatusLabel1.Text = "Error"
                    LogError("Clear test topic error", ex)
                    MsgBox(ex.Message, MsgBoxStyle.Critical)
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

        If tbMachineTopic.Text <> "" Then
            deviceName = tbMachineTopic.Text
            My.Settings.MachineName = deviceName
            My.Settings.Save()

            MsgBox("Updated Device ID to: " & deviceName.ToString)
        Else
            MsgBox("Device ID is: " & deviceName.ToString)
        End If

        ' Dim i As Integer = 1

        'Dim Device As String = "CNCRouter"
        Dim entityList As New List(Of String) From {"estop_status", "limit_status", "run_status", "spindle_status", "run_time", "current_line", "percent_complete"}

        For Each entity In entityList
            Dim entityID As String
            entityID = entity

            PublishDiscoveryMessage(deviceName, entity, entityID)
            'i = i + 1

        Next

    End Sub

    Private Sub PublishDiscoveryMessage(devicename As String, entityname As String, entityIdentifier As String)
        ' Home Assistant MQTT Discovery topic format:
        ' <discovery_prefix>/<component>/[<node_id>/]<object_id>/config
        ' Default discovery prefix is "homeassistant"

        Dim uniqueId As String = devicename & "_" & entityIdentifier ' "my_custom_device_UCCNC_001"
        ' Dim sensorName As String = "run_status"
        ' Dim entityIdentifier As String = "UCCNC_001"
        ' Dim deviceName = "CNC_Router"
        Dim mfg = "CraftyCNC"

        Dim discoveryTopic As String = "homeassistant/sensor/" & devicename & "/" & entityname & "/config"
        Dim stateTopic As String = devicename & "/" & entityname & "/state"

        '' Create the discovery payload as a JSON string
        'Dim discoveryPayload As New With {
        '    .name = entityname,
        '    .unique_id = uniqueId,
        '    .state_topic = stateTopic,
        '    .unit_of_measurement = "",
        '.device_class = "",
        '.device = New With {
        '        .identifiers = "UCMQTT",
        '        .name = devicename,
        '        .manufacturer = mfg
        '    }
        '}

        ' Create the discovery payload as a JSON string, Deleted UOM and DeviceClass based on testing
        Dim discoveryPayload As New With {
            .name = entityname,
            .unique_id = uniqueId,
            .state_topic = stateTopic,
            .device_class = GetDeviceClass(entityname),
            .unit_of_measurement = GetUnitOfMeasurement(entityname),
            .icon = GetIcon(entityname),
            .device = New With {
                .identifiers = "UCMQTT",
                .name = devicename,
                .manufacturer = mfg
            }
        }

        Dim jsonPayload As String = Newtonsoft.Json.JsonConvert.SerializeObject(discoveryPayload)
        Dim payloadBytes As Byte() = Encoding.UTF8.GetBytes(jsonPayload)

        ' Publish the message with the RETAIN flag set to True
        client.Publish(discoveryTopic, payloadBytes, MqttMsgBase.QOS_LEVEL_AT_LEAST_ONCE, True)
        ToolStripStatusLabel1.Text = ($"Published discovery message To topic: {discoveryTopic}")


    End Sub

    ' Helper functions for HA discovery payload
    Private Function GetDeviceClass(entityname As String) As String
        Select Case entityname
            Case "run_time"
                Return "duration"
            Case "current_line", "percent_complete"
                Return "measurement"
            Case Else
                Return "" ' No device_class for status sensors
        End Select
    End Function

    Private Function GetUnitOfMeasurement(entityname As String) As String
        Select Case entityname
            Case "run_time"
                Return "s"
            Case "current_line"
                Return "lines"
            Case "percent_complete"
                Return "%"
            Case Else
                Return "" ' No unit for status sensors
        End Select
    End Function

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

        ' deviceName = tbTopic.Text

        faultcheck()

        If PluginMain.filefinished = True Then

            If cbDCOff.Checked Then
                DC_CommandOFF()
            End If

            PluginMain.filefinished = False

        End If

    End Sub

    Private Sub DC_CommandOFF()

        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            Dim DCTopic As String = tbDCTopic.Text.Trim()
            If DCTopic.Length = 0 Then
                ToolStripStatusLabel1.Text = "Dust collector topic is empty - OFF not sent"
                Return
            End If

            Try
                Dim Qos As Byte = SelectedQos(cbQOS)
                client.Publish(DCTopic, Encoding.Default.GetBytes("OFF"), Qos, False)
                ToolStripStatusLabel1.Text = "Publish to " + "{" + DCTopic + "}"
            Catch ex As Exception
                ToolStripStatusLabel1.Text = "Error"
                MsgBox(ex.Message, MsgBoxStyle.Critical)

            End Try

        Else
            ToolStripStatusLabel1.Text = "Disconnected !! Publish procedure is not valid"
        End If
    End Sub

    Private Sub SendMQTT(deviceName As String, entityName As String, payload As String)

        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            If (Me.deviceName.Length <> 0) Then

                Try
                    Dim messageTopic As String

                    messageTopic = deviceName & "/" & entityName & "/state"

                    Dim Qos As Byte = SelectedQos(cbQOS)
                    client.Publish(messageTopic, Encoding.Default.GetBytes(payload), Qos, False)
                    ToolStripStatusLabel1.Text = "Publish to " + "{" + tbMachineTopic.Text + "}"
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

    Public Function faultcheck() As Boolean

        faultcheck = False

        If ChkBoxEstop.Checked Then

            sensorName = "estop_status"

            If UC.GetLED(LED_RESET) Or UC.GetLED(LED_ESTOP) Then ' Check for Estop and Reset
                Try

                    statusPayload = "Estop"

                Catch ex As Exception
                    LogError("E-stop check error", ex)
                End Try

            Else

                statusPayload = "Cleared"

            End If

            SendMQTT(deviceName, sensorName, statusPayload)

        End If

        If chkboxLimit.Checked Then
            sensorName = "limit_status"

            If UC.GetLED(LED_HARD_LIMIT) Then ' Check for Hard Limit
                Try

                    statusPayload = "Hard Limit"

                Catch ex As Exception
                    LogError("Hard limit check error", ex)
                End Try

            ElseIf UC.GetLED(LED_SOFT_LIMIT) Then
                Try

                    statusPayload = "Soft Limit"
                    'UC.AddStatusmessage("UC MQTT Detected Soft Limit")

                Catch ex As Exception
                    LogError("Soft limit check error", ex)
                End Try

            Else

                statusPayload = "Cleared"

            End If

            SendMQTT(deviceName, sensorName, statusPayload)

        End If

        If chkboxCycleDone.Checked Then
            sensorName = "run_status"

            If UC.GetLED(LED_RUN) Then ' Check for Run state
                Try

                    statusPayload = "Running"

                Catch ex As Exception
                    LogError("Cycle done check error", ex)
                End Try

            Else

                statusPayload = "Idle"

            End If

            SendMQTT(deviceName, sensorName, statusPayload)

        End If

        If chkboxSpindle.Checked Then
            sensorName = "spindle_status"

            If UC.GetLED(LED_SPINDLE_CW) Or UC.GetLED(LED_SPINDLE_CCW) Then ' Check for Spindle CW or CCW
                Try

                    statusPayload = "Running"

                Catch ex As Exception
                    LogError("Spindle check error", ex)
                End Try

            Else

                statusPayload = "Idle"

            End If

            SendMQTT(deviceName, sensorName, statusPayload)

        End If

        Try
            sensorName = "current_line"
            statusPayload = UC.Getcurrentgcodelinenumber.ToString
            SendMQTT(deviceName, sensorName, statusPayload)

            Dim pctcomplete As String
            If UC.GetLED(LED_RUN) Then ' Check for Run state (same LED as run_status)
                sensorName = "percent_complete"
                Dim curline As Integer = Convert.ToInt32(UC.Getcurrentgcodelinenumber)
                Dim totallines As Integer = Convert.ToInt32(UC.Getfield(True, FIELD_TOTAL_LINES)) ' total object field from job status page

                If totallines <> 0 Then
                    pctcomplete = fn(curline / totallines * 100)
                    statusPayload = FormatNumber(pctcomplete, 2).ToString

                Else
                    pctcomplete = "NA"
                    statusPayload = pctcomplete

                End If
            Else
                pctcomplete = "NA"
                statusPayload = pctcomplete

            End If
            SendMQTT(deviceName, sensorName, statusPayload)

        Catch ex As Exception
            LogError("Current line/percent complete error", ex)
        End Try

        Try
            sensorName = "run_time"

            statusPayload = (UC.Getfield(True, FIELD_RUN_TIME)) ' Time field

            SendMQTT(deviceName, sensorName, statusPayload)
        Catch ex As Exception
            LogError("Run time error", ex)
        End Try

    End Function

#End Region

#Region "TextBoxes & Form stuff"


    Protected Overrides Function ProcessCmdKey(ByRef msg As System.Windows.Forms.Message, ByVal keyData As System.Windows.Forms.Keys) As Boolean
        Select Case keyData
            Case Keys.F2
                ' Do something 

            Case Keys.F3
                ' Do more

            Case Keys.Escape
                ' Crap

            Case Keys.F12
                'RecordPoint()

                'Case Keys.Space
                'Button10.PerformClick()

            Case Else
                Return MyBase.ProcessCmdKey(msg, keyData)

        End Select

        Return True
    End Function

#End Region

#Region "Buttons"

    '
    Private Sub btnSaveSettings_Click(sender As Object, e As EventArgs) Handles btnSaveSettings.Click
        formsave()
    End Sub

#End Region

#Region "Checkbox toggles"

    Private Sub button4_Click(sender As Object, e As EventArgs) Handles btnLEDHelp.Click
        linkLabel1.LinkVisited = True
        ' //Call the Process.Start method to open the default browser 
        ' //with a URL:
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

        'Label5.Text = LEDState(i)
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

#Region "Toggle mail active"

    Private Sub NotifyIcon1_MouseDoubleClick(sender As Object, e As MouseEventArgs) Handles NotifyIcon1.MouseDoubleClick

        toggleEnable()

        'MessageBox.Show("Someone just double clicked on the icon!")
        'NotifyIcon1.Visible = False
    End Sub

    Private Sub Enable(sender As Object, e As EventArgs) Handles btnEngableToggle.Click
        toggleEnable()
        PluginMain.filefinished = False
    End Sub

    Private Sub toggleEnable()
        If enablemail = True Then
            Dodisablemail()
        Else
            Doenablemail()
            ' timerUpdate.Enabled = False

        End If
    End Sub

    Sub Dodisablemail()
        enablemail = False

        NotifyIcon1.BalloonTipTitle = "UC MQTT - Disabled"
        NotifyIcon1.BalloonTipText = "Disabling email sending"
        NotifyIcon1.Text = "UC MQTT Disabling"
        NotifyIcon1.ShowBalloonTip(5000)
        NotifyIcon1.Icon = My.Resources.Red

        btnEngableToggle.Text = "Click to enable"
        btnEngableToggle.BackColor = Color.PaleVioletRed

        timerUpdate.Enabled = False

    End Sub

    Sub Doenablemail()
        Try
            'MyWait(2)

            If (Me.deviceName.Length <> 0) Then
                If (client IsNot Nothing AndAlso client.IsConnected()) Then

                    enablemail = True
                    NotifyIcon1.BalloonTipTitle = "UC MQTT - Enabled"
                    NotifyIcon1.BalloonTipText = "Enabling email sending"
                    NotifyIcon1.Text = "UC MQTT Enabled"
                    NotifyIcon1.ShowBalloonTip(5000)
                    NotifyIcon1.Icon = My.Resources.Green

                    btnEngableToggle.Text = "Click to disable"
                    btnEngableToggle.BackColor = Color.PaleGreen
                    'new icon
                    '            NotifyIcon1.Icon = proper

                    timerUpdate.Interval = nudUpdateRate.Value * 1000
                    timerUpdate.Enabled = True

                Else ' Isn't yet connected, try again

                    'MyWait(2)

                    If (client IsNot Nothing AndAlso client.IsConnected()) Then

                        enablemail = True

                        NotifyIcon1.BalloonTipTitle = "UC MQTT - Enabled"
                        NotifyIcon1.BalloonTipText = "Enabling email sending"
                        NotifyIcon1.Text = "UC MQTT Enabled"
                        NotifyIcon1.ShowBalloonTip(5000)
                        NotifyIcon1.Icon = My.Resources.Green

                        btnEngableToggle.Text = "Click to disable"
                        btnEngableToggle.BackColor = Color.PaleGreen
                        'new icon
                        '            NotifyIcon1.Icon = proper

                        timerUpdate.Interval = nudUpdateRate.Value * 1000
                        timerUpdate.Enabled = True

                    Else

                        MessageBox.Show("Need to  Connect to MQTT Servier...")
                    End If

                End If
                MessageBox.Show("Need to setup Device Name and Connect to MQTT Servier")

            End If

            'enablemail = True

            'NotifyIcon1.BalloonTipTitle = "UC MQTT - Enabled"
            'NotifyIcon1.BalloonTipText = "Enabling email sending"
            'NotifyIcon1.Text = "UC MQTT Enabled"
            'NotifyIcon1.ShowBalloonTip(5000)
            'NotifyIcon1.Icon = My.Resources.Green

            'btnEngableToggle.Text = "Click to disable"
            'btnEngableToggle.BackColor = Color.PaleGreen
            ''new icon
            ''            NotifyIcon1.Icon = proper

            'timerUpdate.Interval = nudUpdateRate.Value * 1000
            'timerUpdate.Enabled = True
        Catch ex As Exception
            MessageBox.Show(ex.ToString)
        End Try
    End Sub

#End Region

    Public Sub formsave()

        Try
            Dim xmlpath As String = Application.StartupPath & "\plugins\UC MQTT.xml"
            Dim serializer As New FormSerialisor

            serializer.Serialise(Me, xmlpath)

        Catch ex As Exception
            MsgBox("Error saving settings to XML file.")

        End Try

        My.Settings.MachineName = tbMachineTopic.Text
        My.Settings.Broker = tbBroker.Text
        My.Settings.Port = tbPort.Text
        My.Settings.autoConnect = cbAutoConnect.Checked
        My.Settings.autoEnable = chkboxAutoEnable.Checked
        My.Settings.dcOffEnabled = cbDCOff.Checked
        My.Settings.dcTopic = tbDCTopic.Text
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
        Doenablemail()
    End Sub

    Private Sub DisableToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles DisableToolStripMenuItem.Click
        Dodisablemail()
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
        timerUpdate.Interval = nudUpdateRate.Value * 1000
    End Sub

    Private Sub Button1_Click(sender As Object, e As EventArgs) Handles Button1.Click
        If (client IsNot Nothing AndAlso client.IsConnected()) Then
            SetupDiscoveryForAll()

        Else
            MessageBox.Show("Connect to MQTT server first.")
        End If

    End Sub

    Private Sub Button2_Click(sender As Object, e As EventArgs) Handles Button2.Click
        DC_CommandOFF()
    End Sub

    'Private Sub cbAutoConnect_CheckedChanged(sender As Object, e As EventArgs) Handles cbAutoConnect.CheckedChanged
    '    If (client IsNot Nothing AndAlso client.IsConnected()) Then
    '        'My.Settings.autoConnect = True
    '        'My.Settings.Save()

    '    Else
    '        cbAutoConnect.Checked = False
    '        ' MessageBox.Show("Connect to MQTT server and save settings first.")

    '    End If

    'End Sub

    'Private Sub chkboxAutoEnable_CheckedChanged(sender As Object, e As EventArgs) Handles chkboxAutoEnable.CheckedChanged
    '    If (client IsNot Nothing AndAlso client.IsConnected()) Then
    '        'My.Settings.autoEnable = True
    '        'My.Settings.Save()
    '    Else
    '        chkboxAutoEnable.Checked = False
    '        ' MessageBox.Show("Connect to MQTT server and save settings first.")

    '    End If
    'End Sub


End Class


Public Class FormSerialisor
    Sub Serialise(ByVal c As Control, ByVal XmlFileName As String)
        Dim xmlSerialisedForm As XmlTextWriter = New XmlTextWriter(XmlFileName, System.Text.Encoding.[Default])
        xmlSerialisedForm.Formatting = Formatting.Indented
        xmlSerialisedForm.WriteStartDocument()
        xmlSerialisedForm.WriteStartElement("ChildForm")
        AddChildControls(xmlSerialisedForm, c)
        xmlSerialisedForm.WriteEndElement()
        xmlSerialisedForm.WriteEndDocument()
        xmlSerialisedForm.Flush()
        xmlSerialisedForm.Close()
    End Sub

    Private Sub AddChildControls(ByVal xmlSerialisedForm As XmlTextWriter, ByVal c As Control)
        For Each childCtrl As Control In c.Controls
            If childCtrl.Tag <> "ignore" Then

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
                Catch
                End Try
            Next
        End If
    End Sub

    Private Sub SetControlProperties(ByVal currentCtrl As Control, ByVal n As XmlNode)
        Dim controlName As String = n.Attributes("Name").Value
        Dim controlType As String = n.Attributes("Type").Value
        Dim ctrl As Control() = currentCtrl.Controls.Find(controlName, True)

        If ctrl.Length = 0 Then
            MessageBox.Show("can't find control")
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
                    MessageBox.Show("wrong type")
                End If
            Else
                MessageBox.Show("can't find")
            End If
        End If
    End Sub

    Private Function GetImmediateChildControl(ByVal ctrl As Control(), ByVal currentCtrl As Control) As Control
        Dim c As Control = Nothing

        For i As Integer = 0 To ctrl.Length - 1

            If (ctrl(i).Parent.Name = currentCtrl.Name) OrElse (TypeOf currentCtrl Is SplitContainer AndAlso ctrl(i).Parent.Parent.Name = currentCtrl.Name) Then
                c = ctrl(i)
                Exit For
            End If
        Next

        Return c
    End Function
End Class