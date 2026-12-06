Option Explicit Off

Imports System.Threading
Imports System.Windows.Forms
Imports System.Text
Imports System.Drawing
Imports System.Data






'Public
Public Class UCCNCplugin
    Public UC As Plugininterface.Entry

    ' LoopStop/LoopWorking: written from the UI thread, polled from UCCNC's 25Hz loop
    ' thread. Volatile semantics are provided by the VolatileRead/VolatileWrite helpers
    ' below (VB.NET has no volatile field attribute).
    Private _loopStop As Boolean
    Private _loopWorking As Boolean

    Friend Property LoopStop As Boolean
        Get
            Return VolatileReadFlag(_loopStop)
        End Get
        Set(value As Boolean)
            VolatileWriteFlag(_loopStop, value)
        End Set
    End Property

    Friend Property LoopWorking As Boolean
        Get
            Return VolatileReadFlag(_loopWorking)
        End Get
        Set(value As Boolean)
            VolatileWriteFlag(_loopWorking, value)
        End Set
    End Property

    ' Cached copy of the form's update-rate setting (seconds).
    ' Loop_event runs on UCCNC's loop thread and must not touch WinForms controls.
    ' Written by the UI thread, read by the loop thread; an Integer read/write is atomic.
    Friend UpdateRateSec As Integer = 1

    ' Volatile read/write helpers (System.Threading.Volatile in .NET 4.5+)
    Private Shared Function VolatileReadFlag(ByRef location As Boolean) As Boolean
        Return System.Threading.Volatile.Read(location)
    End Function

    Private Shared Sub VolatileWriteFlag(ByRef location As Boolean, value As Boolean)
        System.Threading.Volatile.Write(location, value)
    End Sub

    Dim FirstRun As Boolean = True
    Dim MyForm As PluginForm

    Public running As Boolean
    Public lastrunning As Boolean = False
    
    ' Thread-safe filefinished flag
    Private _filefinished As Boolean = False
    Private _filefinishedLock As New Object()
    
    Public Property filefinished As Boolean
        Get
            SyncLock _filefinishedLock
                Return _filefinished
            End SyncLock
        End Get
        Set(value As Boolean)
            SyncLock _filefinishedLock
                _filefinished = value
            End SyncLock
        End Set
    End Property

    ' Thread-safe runstarted flag. Raised on the idle-to-running transition of the RUN LED
    ' (not debounced, so the dust collector turns on as soon as the cycle begins) and
    ' consumed (reset) by the form's update timer.
    Private _runstarted As Boolean = False
    Private _runstartedLock As New Object()

    Public Property runstarted As Boolean
        Get
            SyncLock _runstartedLock
                Return _runstarted
            End SyncLock
        End Get
        Set(value As Boolean)
            SyncLock _runstartedLock
                _runstarted = value
            End SyncLock
        End Set
    End Property

    Private _swenab As New Stopwatch
    Private _swdisab As New Stopwatch
    Private incycle As Boolean = False



    ' Called when the plugin is initialised.
    ' The parameter is the Plugin interface object which contains all functions prototypes for calls and callbacks.
    Public Sub Init_event(UC As Plugininterface.Entry)
        Me.UC = UC
        MyForm = New PluginForm(Me)
    End Sub

    ' Called when the plugin is loaded, the author of the plugin should set the details of the plugin here.
    Public Function Getproperties_event(ByVal Properties As Plugininterface.Entry.Pluginproperties) As Plugininterface.Entry.Pluginproperties
        Properties.author = "E Brust / CraftyCNC"
        Properties.pluginname = "UC_MQTT"
        Properties.pluginversion = "1.000"
        'Properties.pluginversion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString ' Get version from Assembly info
        Return Properties
    End Function

    ' Called from UCCNC when the user presses the Configuration button in the Plugin configuration menu.
    ' Typically the plugin configuration window is shown to the user.
    Public Sub Configure_event()
        Dim CForm As New ConfigForm(Me)
        CForm.Show()
    End Sub

    ' Called from UCCNC when the plugin is loaded and started.
    Public Sub Startup_event()
        If MyForm.IsDisposed Then
            MyForm = New PluginForm(Me)
            LoopStop = False
        End If
        MyForm.Show()
    End Sub

    ' Called when the Pluginshowup(string Pluginfilename); function is executed in the UCCNC.
    Public Sub Showup_event()
        If MyForm.IsDisposed Then
            MyForm = New PluginForm(Me)
            LoopStop = False
        End If
        MyForm.Show()
        MyForm.BringToFront()
    End Sub

    ' Called when the UCCNC software is closing.
    Public Sub Shutdown_event()
        Try
            If MyForm IsNot Nothing AndAlso Not MyForm.IsDisposed Then
                MyForm.ShutdownClose()
            End If
        Catch ex As Exception

        End Try
    End Sub

    ' Called in a loop with a 25Hz interval.
    Public Sub Loop_event()
        If LoopStop Then
            Return
        End If
        If MyForm Is Nothing OrElse MyForm.IsDisposed Then
            Return
        End If
        LoopWorking = True
        If FirstRun Then
            FirstRun = False
            ' Write code here which has to be run on first cycle only...
        End If



        Try


            running = UC.GetLED(54)  ' The 'RUN' LED is on or off?

            ' Detect end of a G-code run: the RUN LED must have been on for longer than the
            ' time delay (so very short runs are ignored), then drop. filefinished is raised
            ' once at that moment and consumed by the form's update timer.
            If Not lastrunning And running Then ' LED 54 just went from off to on
                ' Raise the start-of-run event right away (not debounced like the
                ' end-of-run event) so the dust collector turns on as soon as the
                ' cycle begins, before cutting starts producing dust.
                runstarted = True

                _swenab.Start()

                _swdisab.Stop()
                _swdisab.Reset()
            End If

            If incycle And lastrunning And Not running Then ' LED 54 just went from on to off
                _swenab.Stop()
                _swenab.Reset()

                _swdisab.Start()

                filefinished = True
            End If

            If _swenab.ElapsedMilliseconds > UpdateRateSec * 1000 And running Then
                incycle = True

                _swenab.Stop()
                _swenab.Reset()
            End If

            If _swdisab.ElapsedMilliseconds > UpdateRateSec * 1000 And Not running Then
                ' filefinished was already raised when the RUN LED dropped; don't raise it twice
                _swdisab.Stop()
                _swdisab.Reset()
                incycle = False
            End If

            lastrunning = running
        Catch ex As Exception
            ' Log the error but don't crash the plugin
            MyForm.LogError("Loop_event error", ex)
        End Try
        LoopWorking = False
        ' Console.WriteLine("" + Convert.ToInt32("A"))
    End Sub

    ' This is a direct function call addressed to this plugin dll
    ' The function can be called by macros or by another plugin
    ' The passed parameter is an object and the return value is also an object
    Public Function Informplugin_event(Message As Object) As Object
        If Not (MyForm Is Nothing Or MyForm.IsDisposed) Then
            If TypeOf Message Is String Then
                Dim receivedstr As String = Message
                ' No MsgBox: this callback runs on UCCNC's thread and a modal dialog
                ' would hang UCCNC until someone dismisses it
                MyForm.LogInfo("Informplugin message received: " & receivedstr)
            End If
        End If
        Dim returnstr As String = "Return string by Plugintest"
        Return returnstr
    End Function

    ' This is a function call made to all plugin dll files
    ' The function can be called by macros or by another plugin
    ' The passed parameter is an object and there is no return value
    Public Sub Informplugins_event(Message As Object)
        If Not (MyForm Is Nothing Or MyForm.IsDisposed) Then
            If TypeOf Message Is String Then
                Dim receivedstr As String = Message
                ' No MsgBox: this callback runs on UCCNC's thread and a modal dialog
                ' would hang UCCNC until someone dismisses it
                MyForm.LogInfo("Informplugins message received: " & receivedstr)
            End If
        End If
    End Sub

    ' Called when the user presses a button on the UCCNC GUI or if a Callbutton function is executed.
    ' The int buttonnumber parameter is the ID of the caller button.
    ' The bool onscreen parameter is true if the button was pressed on the GUI and is false if the Callbutton function was called.
    Public Sub Buttonpress_event(ByVal ButtonNumber As Integer, ByVal OnScreen As Boolean)
        If OnScreen Then
            If ButtonNumber = 128 Then
                ' Code...
            End If
        End If
    End Sub

    ' Called when the user clicks and enters a Textfield on the screen
    ' The labelnumber parameter is the ID of the accessed Textfield
    ' The bool Ismainscreen parameter is true is the Textfield is on the main screen and false if it is on the jog screen
    Public Sub Textfieldclick_event(labelnumber As Integer, Ismainscreen As Boolean)
        If Ismainscreen Then
            If labelnumber = 1000 Then
                ' Your code here...
            End If
        End If
    End Sub

    ' Called when the user enters text into the Textfield and it gets validated
    ' The labelnumber parameter is the ID of the accessed Textfield
    ' The bool Ismainscreen parameter is true is the Textfield is on the main screen and false if it is on the jog screen.
    ' The text parameter is the text entered and validated by the user
    Public Sub Textfieldtexttyped_event(labelnumber As Integer, Ismainscreen As Boolean, text As String)
        If Ismainscreen Then
            If labelnumber = 1000 Then
                ' Your code here...
            End If
        End If
    End Sub

    ' Called when the user presses the Cycle start button and before the Cycle starts
    ' This event may be used to show messages or do actions on Cycle start 
    ' For example to cancel the Cycle if a condition met before the Cycle starts with calling the Button code 130 Cycle stop
    Public Sub Cyclethreadstart_event()
        ' MsgBox("Cycle is starting...")
    End Sub

    Public Sub Cyclethreadstop_event()
        ' MsgBox("Cycle is stopping...")
    End Sub

    Public Sub Toolpathclick_event(X As Double, Y As Double, Istopview As Boolean)
        ' Toolpath clicked
    End Sub

    ' Public Function Get_event(pluginfilename As String, exec As Executer) As Boolean ---->>>> ?


End Class






