
FUNCTION_BLOCK CyclicOperations (* *) (*$GROUP=User,$CAT=User,$GROUPICON=User.png,$CATICON=User.png*)
	VAR_INPUT
		Instance : REFERENCE TO s_DebuggingComType;
	END_VAR
	VAR
		FB_DebugCom : FBCom;
		DebugComConfig : s_FBComConfigType;
		FB_ConvertHeader    : ConvertHeader         ;
		FB_ConvertReceivedata : ConvertReceiveData  ;
		b_Enable           : BOOL                   ;
		b_Communicate       : BOOL  := FALSE        ;
		b_DataReceived       : BOOL                 ;
		b_AbortCommunication: BOOL                  ;
		b_Sending           : BOOL                  ;
		b_Send_Pending      : BOOL                  ; (* Sendeauftrag erteilt, Baustein hat noch nicht reagiert *)
		b_Packet_Quit       : BOOL                  ;
		b_Data_Fail         : BOOL                  ;
		u16SendDataLength   : UINT                  ;
		u16ReceivedLength   : UDINT                 ; 
		ui_pointer          : DINT                  ;
		ui_Packet_Length    : UINT                  ;
		ui_pointer_Data_in  : UINT                  ; 
		i_Rec_Versuche      : INT                   ;
		usi_Lfd_Nr_Rec       : USINT                  ;
        ton_SendCycle       : TON                   ; (* Wartezeit auf Quittung *)
        ton_SendPending     : TON                   ;
        ui_Slot             : UINT                  ; (* Platz im Sendefenster *)
        Window              : s_DebugWindowType     ; (* Gesendete, noch nicht quittierte Telegramme *)
        i_Temp              : INT                   ;
        b_Trace             : BOOL                  ; (* Trace-Gruppe statt Meldung senden *)
        b_String            : BOOL                  ;
		            
		e_StepSend         : e_DebugStepSend        ;
            
		aby_SendBuffer : ARRAY [0..ui_Max_Send_DataSize] OF BYTE;
		aby_ReceiveBuffer : ARRAY [0..ui_Receive_Buffer_Size] OF BYTE;
		aby_TempBuffer : ARRAY [0..ui_RecDataLength_Quit] OF BYTE;  
		aby_Temp : ARRAY[0..ui_Max_Send_DataSize] OF BYTE;
	END_VAR
END_FUNCTION_BLOCK

FUNCTION_BLOCK Add_Debug_String (*//======= Add_Debug_String ===========================================================
// Funktion         : Diese Funktion fügt einen neuen Text und die aktuelle Zeit zum Puffer hinzu 
//                    
// Eingansparameter : 
//               str_Text            : zu schreibender Text (STRING[80])
//
// Rückgabewert : 
// 
// Unterprogramme   : keine
//
// Benötigte Units  :   
// 
// Aenderungen      : 
//
// Aenderungsdatum  :
//
//----------------------------------------------------------------------------------------*) (*$GROUP=User,$CAT=User,$GROUPICON=User.png,$CATICON=User.png*)
	VAR_INPUT
		Instance : REFERENCE TO s_DebuggingComType;
		str_Text : STRING[80];
	END_VAR
	VAR
        realtime : DTStructureGetTime;
		ActTime : DTStructure;
	END_VAR
END_FUNCTION_BLOCK

FUNCTION_BLOCK Add_Debug_Data (*//======= Add_Debug_Data ===========================================================
// Funktion         : Diese Funktion fügt einen neuen Text, neue Daten und die aktuelle Zeit zum Puffer hinzu 
//                    
// Eingansparameter : 
//               str_Text            : zu schreibender Text (STRING[80])
//               i_DataType          : Datentyp in aby_Data (INT)   
//               aby_Data            : Daten (ARRAY[0..1372] OF BYTE) 
//               ui_DataSize         : Länge der übergebenen Daten (UINT)
//
// Rückgabewert : 
// 
// Unterprogramme   : keine
//
// Benötigte Units  :   
// 
// Aenderungen      : 
//
// Aenderungsdatum  :
//
//----------------------------------------------------------------------------------------*) (*$GROUP=User,$CAT=User,$GROUPICON=User.png,$CATICON=User.png*)
	VAR_INPUT
		Instance : REFERENCE TO s_DebuggingComType;
		str_Text : STRING[80];
		i_DataType : INT;
		aby_Data : ARRAY[0..ui_Data_Length_Pure_Data] OF BYTE;
		ui_DataSize : UINT;
	END_VAR
	VAR
        realtime : DTStructureGetTime;
		ActTime : DTStructure;
	END_VAR
END_FUNCTION_BLOCK

FUNCTION_BLOCK Add_Debug_Trace (*//======= Add_Debug_Trace ===========================================================
// Funktion         : Dieser Funktionsbaustein zeichnet bei jedem Aufruf die Werte von bis zu 8 Signalen auf
//                    und sendet sie in Gruppen an KuglerLog, solange b_Enable = TRUE ist (Endlos-Trace).
//                    Aufruf in der Taskklasse, deren Zyklus aufgezeichnet werden soll.
//                    Alle Aufrufe müssen über DebuggingCom.AddTrace und aus einer einzigen Task erfolgen,
//                    da der Puffer nur einen Schreiber haben darf.
//
// Eingangsparameter :
//               b_Enable            : Aufzeichnung läuft (BOOL), steigende Flanke startet eine neue Aufzeichnung
//               str_Name            : Name der Aufzeichnung (STRING[80])
//               udi_CycleTime       : Zykluszeit der aufrufenden Task in Mikrosekunden (UDINT)
//               ui_Divider          : Nur jeden n-ten Aufruf aufzeichnen, 0 und 1 = jeden (UINT)
//               Signals             : Name, Einheit und aktueller Wert der Signale. Der erste leere Name beendet
//                                     die Liste. BOOL-Signale: b_IsBit = TRUE und r_Value = 0.0 oder 1.0
//
// Ausgangsparameter :
//               b_Active            : Aufzeichnung läuft (BOOL)
//               b_Error             : Zykluszeit oder Name des ersten Signals fehlt (BOOL)
//               udi_LostSamples     : Verlorene Abtastungen dieser Aufzeichnung, weil der Puffer voll war (UDINT)
//
// Beispiel         :
//               DebuggingCom.AddTrace.Signals[0].str_Name := 'Position';
//               DebuggingCom.AddTrace.Signals[0].str_Unit := 'mm';
//               DebuggingCom.AddTrace.Signals[0].r_Value := r_Position;
//               DebuggingCom.AddTrace(b_Enable := b_TraceOn, str_Name := 'Achse 1', udi_CycleTime := 10000);
//
// Daten (Datentyp -2, niederwertiges Byte zuerst) :
//               0  'KT'                                   12 Abstand der Abtastungen in Mikrosekunden (UDINT)
//               2  Version = 1 (USINT)                    16 Anzahl Abtastungen in der Gruppe (UINT)
//               3  Anzahl Signale (USINT)                 18 Position der ersten Abtastung (UINT)
//               4  Nummer der Aufzeichnung (UDINT)        20 je Signal: 1 = BOOL / 0 = REAL, Länge Name, Name,
//               8  Nummer der ersten Abtastung (UDINT)       Länge Einheit, Einheit
//               Danach je Abtastung ein REAL pro Signal. Die Zeit des Telegramms ist die der ersten Abtastung.
//
//----------------------------------------------------------------------------------------*) (*$GROUP=User,$CAT=User,$GROUPICON=User.png,$CATICON=User.png*)
	VAR_INPUT
		Instance : REFERENCE TO s_DebuggingComType;
		b_Enable : BOOL;
		str_Name : STRING[80];
		udi_CycleTime : UDINT;
		ui_Divider : UINT;
		Signals : ARRAY[0..ui_Trace_Max_Signal] OF s_DebugTraceSignalType;
	END_VAR
	VAR_OUTPUT
		b_Active : BOOL;
		b_Error : BOOL;
		udi_LostSamples : UDINT;
	END_VAR
	VAR
		realtime : DTStructureGetTime;
		ActTime : DTStructure;
		udi_Recording : UDINT; (* Nummer der Aufzeichnung *)
		udi_SampleNumber : UDINT; (* Nummer der nächsten Abtastung *)
		udi_Period : UDINT; (* Abstand der Abtastungen in Mikrosekunden *)
		ui_CallCount : UINT; (* Aufrufe seit der letzten Abtastung *)
		ui_SignalCount : UINT; (* Signale in der aktuellen Gruppe *)
		ui_GroupCount : UINT; (* Abtastungen in der aktuellen Gruppe *)
		ui_GroupSize : UINT; (* Abtastungen einer vollen Gruppe *)
		ui_Pos : UINT; (* Nächstes Byte in der aktuellen Gruppe *)
		ui_Write : UINT;
		ui_Next : UINT;
		ui_Signal : UINT;
		b_Run : BOOL;
		b_Publish : BOOL;
		by_Temp : BYTE;
		usi_Length : USINT;
		udi_Temp : UDINT;
	END_VAR
END_FUNCTION_BLOCK

FUNCTION MakeData : USINT
	(*//======= MakeData ===========================================================
	// Funktion         : Diese Funktion konvertiert den Debugtext in ein Bytearray 
	//                    
	// Eingansparameter : 
	//
	// Durchgangsparameter : 
	//               Data            : Datengrundlage (s_DebugDataType)
	//           aby_Result          : Ergebnis (ARRAY[0..ui_Max_Send_DataSize-1] OF BYTE)
	//
	// Rückgabewert : 
	// 
	// Unterprogramme   : keine
	//
	// Benötigte Units  :   
	// 
	// Aenderungen      : 
	//
	// Aenderungsdatum  :
	//
	//----------------------------------------------------------------------------------------*)
        
	VAR_IN_OUT
		Data : s_DebugDataType; (* Datengrundlage *)
		aby_Result : ARRAY[0..ui_Max_Send_DataSize] OF BYTE; (* Ergebnis *)
	END_VAR
        
	VAR
		i_Temp : INT;
		by_Temp : BYTE;
		tod_Temp : TIME_OF_DAY;
		udi_Temp : UDINT;
	END_VAR
        
		END_FUNCTION
    
FUNCTION GetNextTelegramNo : USINT
	VAR_IN_OUT
		usi_ActNo : USINT;
	END_VAR    
		END_FUNCTION
    
FUNCTION MakeSendData : USINT
	(*//======= MakeSendData ===========================================================
	// Funktion         : Diese Funktion setzt den Header und Footer an die Nutdaten 
	//                    
	// Eingansparameter : 
	//               ui_DataLength      : genutzte Übergabedatenlänge (UINT)
	//               usi_lfd_Nr         : Telegrammlaufnummer (USINT)
	//
	// Durchgangsparameter :
	//               aby_SourceData     : Datenarray (ARRAY[0..ui_Max_Send_DataSize] OF BYTE)
	//               aby_Result         : Datenarray (ARRAY[0..ui_Max_Send_DataSize - 1] OF BYTE)
	//
	// Rückgabewert : 
	// 
	// Unterprogramme   : keine
	//
	// Benötigte Units  :   
	// 
	// Aenderungen      : 
	//
	// Aenderungsdatum  :
	//
	//----------------------------------------------------------------------------------------*)  
	VAR_INPUT
		ui_DataLength : UINT;
		usi_lfd_Nr : USINT;
		i_TelegrammType : INT;
	END_VAR
        
	VAR_IN_OUT
		aby_SourceData : ARRAY[0..ui_Max_Send_DataSize] OF BYTE; 
		aby_Result : ARRAY[0..ui_Max_Send_DataSize] OF BYTE;
	END_VAR
        
	VAR
		by_Temp     : BYTE;
		i_Temp : INT;
	END_VAR
			END_FUNCTION
    
FUNCTION MarkTelegramAcknowledged : USINT
	(*//======= MarkTelegramAcknowledged ===========================================================
	// Funktion         : Diese Funktion gibt den Platz des quittierten Telegramms im Sendefenster frei
	//                    
	// Eingansparameter : 
	//               usi_lfd_Nr         : Telegrammlaufnummer der Quittung (USINT)
	//
	// Durchgangsparameter :
	//               Window             : Sendefenster (s_DebugWindowType)
	//
	// Rückgabewert : 
	// 
	//----------------------------------------------------------------------------------------*)
	VAR_INPUT
		usi_lfd_Nr : USINT;
	END_VAR
	VAR_IN_OUT
		Window : s_DebugWindowType;
	END_VAR
	VAR
		ui_Temp : UINT;
	END_VAR
END_FUNCTION

FUNCTION ResendOpenTelegrams : USINT
	(*//======= ResendOpenTelegrams ===========================================================
	// Funktion         : Diese Funktion merkt alle offenen Telegramme zum erneuten Senden vor
	//                    
	// Eingansparameter : 
	//
	// Durchgangsparameter :
	//               Window             : Sendefenster (s_DebugWindowType)
	//
	// Rückgabewert : 
	// 
	//----------------------------------------------------------------------------------------*)
	VAR_IN_OUT
		Window : s_DebugWindowType;
	END_VAR
	VAR
		ui_Temp : UINT;
	END_VAR
END_FUNCTION

FUNCTION FindResendSlot : UINT
	(*//======= FindResendSlot ===========================================================
	// Funktion         : Diese Funktion sucht das älteste Telegramm, das erneut gesendet werden muss
	//                    
	// Eingansparameter : 
	//
	// Durchgangsparameter :
	//               Window             : Sendefenster (s_DebugWindowType)
	//
	// Rückgabewert : 
	//               Platz im Sendefenster, ui_Window_Size wenn kein Telegramm vorgemerkt ist (UINT)
	// 
	//----------------------------------------------------------------------------------------*)
	VAR_IN_OUT
		Window : s_DebugWindowType;
	END_VAR
	VAR
		ui_Temp : UINT;
		ui_Slot : UINT;
	END_VAR
END_FUNCTION

FUNCTION_BLOCK ConvertHeader
	(*//======= ConvertHeader ===========================================================
	// Funktion         : Dieser Funktionsbaustein prüft die empfangenen Headerdaten
	//                 Gibt notwendige Headerdaten aus
	//                    
	// Eingansparameter :
	// 
	// Ein- Ausgansparameter :
	//                   aby_SourceData     : Datenarray (ARRAY[0..ui_RecDataLength_Quit] OF BYTE)              
	//                 
	// Ausgangsparameter: 
	//             usi_lfd_Nr_Rec       : Telegrammlaufnummer (USINT)
	//             i_Telegramm_Nr       : Nummer des empfangenen Telegramms (INT)
	//             ui_TotalDataLength   : erwartete Gesammtdatenmenge (UINT)
	//             b_Data_Ok            : Daten Ok (BOOL)
	//
	// Unterprogramme   : keine
	//
	// Benötigte Units  :  
	// 
	// Aenderungen      : 
	//
	// Aenderungsdatum  :
	//
	//----------------------------------------------------------------------------------------*)
	VAR_IN_OUT 
		aby_SourceData : ARRAY[0..ui_RecDataLength_Quit] OF BYTE; 
	END_VAR
            
	VAR_OUTPUT
		usi_lfd_Nr_Rec : USINT;
		i_Telegramm_Nr : INT;
		ui_TotalDataLength : UINT;
		b_Data_Ok : BOOL;
	END_VAR
        
	VAR
		i_Temp : INT;
	END_VAR
      
		END_FUNCTION_BLOCK
    
FUNCTION_BLOCK ConvertReceiveData
	(*//======= ConvertReceiveData ===========================================================
	// Funktion         : Dieser Funktionsbaustein prüft die empfangenen Daten
	//                 Entfernt Header und Footer
	//                 Gibt notwendige Daten aus
	//                    
	//                    
	// Eingansparameter :
	//               ui_DataLength      : übergebene Nutzdatenlänge (UINT)
	//               i_Telegramm_Nr       : Nummer des empfangenen Telegramms (INT)
	// 
	// Ein- Ausgansparameter :
	//                 
	// Ausgangsparameter: 
	//               b_Data_Ok          : Daten sind ok (BOOL);
	//               
	//
	// Unterprogramme   : keine
	//
	// Benötigte Units  :  
	// 
	// Aenderungen      : 
	//
	// Aenderungsdatum  :
	//
	//----------------------------------------------------------------------------------------*)
	VAR_INPUT
		ui_DataLength : UINT;
		i_Telegramm_Nr : INT;
	END_VAR
        
	VAR_OUTPUT
		b_Data_Ok : BOOL;
	END_VAR         
	
		END_FUNCTION_BLOCK
