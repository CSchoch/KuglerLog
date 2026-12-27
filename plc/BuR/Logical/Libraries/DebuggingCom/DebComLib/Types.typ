TYPE 
	e_DebugDataType : (E_STRING
		,E_DATA
	);
	
	e_DebugStepSend : (STEP_WAIT_FOR_ACTIVATE,
		STEP_SEND_DATA
	);
	
	s_SendDataType : STRUCT   
		Data : ARRAY [0..ui_Max_Send_DataSize] OF BYTE;
		ui_Size : UINT;
	END_STRUCT;

	s_DebugWindowSlotType : STRUCT
		b_InUse : BOOL; (* Telegramm gesendet, Quittung steht aus *)
		b_Resend : BOOL; (* Telegramm muss erneut gesendet werden *)
		usi_lfd_Nr : USINT; (* Telegrammlaufnummer *)
		Telegram : s_SendDataType; (* Komplettes Telegramm zum erneuten Senden *)
	END_STRUCT;

	s_DebugWindowType : STRUCT (* Ringpuffer der offenen Telegramme in Sendereihenfolge *)
		Slots : ARRAY[0..ui_Window_Size] OF s_DebugWindowSlotType;
		ui_Base : UINT; (* Aeltestes offenes Telegramm *)
		ui_Used : UINT; (* Belegte Plaetze ab ui_Base *)
		usi_lfd_Nr : USINT; (* Zuletzt vergebene Telegrammlaufnummer *)
	END_STRUCT;

	s_DebugDataType : STRUCT 
		e_DataType : e_DebugDataType;
		ui_DataSize : UINT;
		(* *)
		tod_Time : TOD;
		dt_Date : DATE;
		str_Description : STRING[80];
		i_DataType : INT;
		aby_Data : ARRAY[0..ui_Data_Length_Pure_Data] OF BYTE;
    END_STRUCT;
        
	s_DebugDataBufferType : STRUCT
		Data : ARRAY[0..ui_Buffer_Size] OF s_DebugDataType;
        Size : INT := 0;
        Index : INT := 0;
	END_STRUCT;

	s_DebugTraceSignalType : STRUCT
		str_Name : STRING[24]; (* Name, der erste leere Name beendet die Liste *)
		str_Unit : STRING[8]; (* Einheit, kann leer bleiben *)
		b_IsBit : BOOL; (* BOOL-Signal, r_Value ist dann 0.0 oder 1.0 *)
		r_Value : REAL; (* Aktueller Wert *)
	END_STRUCT;

	s_DebugTraceBufferType : STRUCT (* Ringpuffer mit einem Schreiber (Add_Debug_Trace) und einem Leser (CyclicOperations) *)
		Data : ARRAY[0..ui_Trace_Buffer_Size] OF s_DebugDataType;
		ui_WriteIndex : UINT := 0;
		ui_ReadIndex : UINT := 0;
	END_STRUCT;

    s_DebuggingComType : STRUCT
        b_init : BOOL := TRUE; (* Initialisierung *)
        b_Connected : BOOL;
        b_Error : BOOL;
        b_Enable_Com : BOOL := TRUE;
        Data : s_DebugDataBufferType;
        Trace : s_DebugTraceBufferType;
        AddString : Add_Debug_String;
        AddData : Add_Debug_Data;
        AddTrace : Add_Debug_Trace;
        TempStr : STRING[80];
        TempStr2 : STRING[80];
        Internal : s_DebugIternalType;
    END_STRUCT;
	
  s_DebugIternalType : STRUCT
    Cyclic : CyclicOperations;
  END_STRUCT;
END_TYPE
