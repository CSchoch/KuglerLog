
(* TODO: Hier einen Kommentar eingeben *)
FUNCTION_BLOCK CyclicOperations
	
	IF Instance.b_init THEN
		DebugComConfig.Connection.b_IsClient := FALSE;
		DebugComConfig.Connection.ui_LocalPort := 5000;
		i_Rec_Versuche := 0;
		
		Instance.b_init := FALSE;
	END_IF;
	
	CASE e_StepSend OF
                
		STEP_WAIT_FOR_ACTIVATE:

			b_AbortCommunication := FALSE;
			b_Communicate := FALSE;
			b_Send_Pending := FALSE;

			IF b_Enable AND Instance.b_Connected THEN
				// Offene Telegramme der letzten Verbindung zuerst senden
				ResendOpenTelegrams(Window := Window);

				e_StepSend := STEP_SEND_DATA;
			END_IF;

		STEP_SEND_DATA:

			// Flankenerzeugung
			b_Communicate := FALSE;

			// Baustein sendet oder reagiert nicht -> Sendeauftrag abgeschlossen
			IF b_Sending OR ton_SendPending.Q THEN
				b_Send_Pending := FALSE;
			END_IF;

			// Keine Quittung innerhalb der Wartezeit empfangen
			IF ton_SendCycle.Q THEN
				ResendOpenTelegrams(Window := Window);
			END_IF;

			IF NOT b_Enable OR NOT Instance.b_Connected OR b_AbortCommunication THEN
				// Kommunikation deaktiviert, Verbindung geschlossen oder Übertragung abgebrochen

				e_StepSend := STEP_WAIT_FOR_ACTIVATE;
			ELSIF NOT b_Sending AND NOT b_Send_Pending THEN
				ui_Slot := FindResendSlot(Window := Window);

				IF ui_Slot >= ui_Window_Size AND Window.ui_Used < ui_Window_Size
					AND (Instance.Data.Size > 0 OR Instance.Trace.ui_ReadIndex <> Instance.Trace.ui_WriteIndex) THEN
					// Neues Telegramm in den nächsten freien Platz eintragen
					ui_Slot := (Window.ui_Base + Window.ui_Used) MOD ui_Window_Size;
					Window.Slots[ui_Slot].usi_lfd_Nr := GetNextTelegramNo(Window.usi_lfd_Nr);

					// Meldungen zuerst, Trace-Gruppen nur wenn keine Meldung wartet
					b_Trace := Instance.Data.Size <= 0;
					IF b_Trace THEN
						b_String := FALSE;
						MakeData(
							Data := Instance.Trace.Data[Instance.Trace.ui_ReadIndex]
							,aby_Result := aby_Temp
							);
					ELSE
						i_Temp := (Instance.Data.Index + (-(Instance.Data.Size) + ui_Buffer_Size)) MOD ui_Buffer_Size;
						b_String := Instance.Data.Data[i_Temp].e_DataType = E_STRING;
						MakeData(
							Data := Instance.Data.Data[i_Temp]
							,aby_Result := aby_Temp
							);
					END_IF;

					IF b_String THEN
						MakeSendData(
							ui_DataLength := ui_Data_Length_String
							,usi_lfd_Nr := Window.Slots[ui_Slot].usi_lfd_Nr
							,i_TelegrammType := 16#3032
							,aby_SourceData := aby_Temp
							,aby_Result := Window.Slots[ui_Slot].Telegram.Data
							);
						Window.Slots[ui_Slot].Telegram.ui_Size := ui_SendDataLength_Debug;
					ELSE
						MakeSendData(
							ui_DataLength := ui_Data_Length_Data
							,usi_lfd_Nr := Window.Slots[ui_Slot].usi_lfd_Nr
							,i_TelegrammType := 16#3033
							,aby_SourceData := aby_Temp
							,aby_Result := Window.Slots[ui_Slot].Telegram.Data
							);
						Window.Slots[ui_Slot].Telegram.ui_Size := ui_SendDataLength_Data;
					END_IF;

					Window.Slots[ui_Slot].b_InUse := TRUE;
					Window.ui_Used := Window.ui_Used + 1;
					IF b_Trace THEN
						Instance.Trace.ui_ReadIndex := (Instance.Trace.ui_ReadIndex + 1) MOD ui_Trace_Buffer_Size;
					ELSE
						Instance.Data.Size := Instance.Data.Size - 1;
					END_IF;
				END_IF;

				IF ui_Slot < ui_Window_Size THEN
					aby_SendBuffer := Window.Slots[ui_Slot].Telegram.Data;
					u16SendDataLength := Window.Slots[ui_Slot].Telegram.ui_Size;
					Window.Slots[ui_Slot].b_Resend := FALSE;
					b_Communicate := TRUE;
					b_Send_Pending := TRUE;
				END_IF;
			END_IF;

		ELSE
			;
	END_CASE;
            
	// Timer für erneutes Senden, falls keine Quittung innerhalb der konfigurierten Wartezeit kommt
	ton_SendCycle (IN := e_StepSend = STEP_SEND_DATA AND Window.ui_Used > 0 AND NOT b_Packet_Quit
		AND NOT b_Send_Pending AND NOT b_Sending AND NOT ton_SendCycle.Q, PT := t_Resend_Timeout);
	b_Packet_Quit := FALSE;

	// Überwachung, falls der Baustein das Senden nicht oder nur innerhalb eines Aufrufs meldet
	ton_SendPending (IN := b_Send_Pending AND NOT ton_SendPending.Q, PT := t#100ms);

	// Zähler Empfangsversuche 
	IF b_Data_Fail THEN
		i_Rec_Versuche := i_Rec_Versuche + 1;
	END_IF;
            
	// Zähler Rücksetzen     
	IF NOT b_Enable THEN
		i_Rec_Versuche := 0;
	END_IF;
        
	IF Instance.b_Enable_Com AND NOT Instance.b_init AND i_Rec_Versuche <= 3 AND NOT FB_DebugCom.error THEN
		b_Enable := TRUE ;
	ELSE
		b_Enable := FALSE ;
		ui_pointer_Data_in := 0;
	END_IF ;

	//call communication function block
	FB_DebugCom(
		enable := b_Enable
		,send := b_Communicate
		,sendDataLength := u16SendDataLength
		,receiveDataLength := SIZEOF(aby_ReceiveBuffer)
		,configurations := DebugComConfig
		,sendBuffer := ADR(aby_SendBuffer)
		,receiveBuffer := ADR(aby_ReceiveBuffer)
	);
	u16ReceivedLength := FB_DebugCom.receivedDataLength;
	Instance.b_Connected := FB_DebugCom.connected;       
	b_DataReceived := FB_DebugCom.dataReceived; 
	b_Sending := FB_DebugCom.sending;
            
    
	b_Data_Fail := FALSE;
        
	IF Instance.b_Connected THEN 
		// Wenn richtige Datenlänge empfangen und in Speicher eintragen  
		IF b_DataReceived THEN
			FOR ui_pointer := 0 TO UDINT_TO_DINT(u16ReceivedLength) - 1 DO
                    
				aby_TempBuffer[ui_pointer_Data_in] := aby_ReceiveBuffer[ui_pointer] ;  
				ui_pointer_Data_in := ui_pointer_Data_in + 1;
                    
				IF ui_pointer_Data_in = ui_Header_Length THEN
					FB_ConvertHeader(
						aby_SourceData := aby_TempBuffer
						//,usi_Lfd_Nr_Rec =>
						// ,i_Telegramm_Nr => 
						//,ui_TotalDataLength => 
						// ,b_Data_Ok 
						);
					usi_Lfd_Nr_Rec := FB_ConvertHeader.usi_lfd_Nr_Rec;
					ui_Packet_Length := FB_ConvertHeader.ui_TotalDataLength;
				END_IF;           
                    
				// Unbekannte Telegrammnummer
				IF ui_pointer_Data_in = ui_Header_Length AND NOT FB_ConvertHeader.b_Data_Ok THEN
					b_Data_Fail := TRUE;
					ui_pointer_Data_in := 0;     
				END_IF;
                    
				IF ui_pointer_Data_in = ui_Packet_Length AND ui_pointer_Data_in > ui_Header_Length THEN
					IF aby_TempBuffer[ui_pointer_Data_in - 1] = 16#03 THEN
						// Ende Datenstream
						FB_ConvertReceivedata(
							ui_DataLength := ui_Packet_Length
						,i_Telegramm_Nr := FB_ConvertHeader.i_Telegramm_Nr 
						// ,b_Data_Ok => 
						);
						CASE FB_ConvertReceivedata.i_Telegramm_Nr OF
                                
							11, 12, 13:
								b_Packet_Quit := FB_ConvertHeader.b_Data_Ok AND FB_ConvertReceivedata.b_Data_Ok;
								IF b_Packet_Quit THEN
									MarkTelegramAcknowledged(usi_lfd_Nr := usi_Lfd_Nr_Rec, Window := Window);
								END_IF;
						END_CASE;
						ui_pointer_Data_in := 0 ;
						i_Rec_Versuche := 0;
					ELSE
						ui_pointer_Data_in := 0 ;
						b_Data_Fail := TRUE;
					END_IF;
				END_IF;     
			END_FOR ;
		END_IF ;
	ELSE
		ui_pointer_Data_in := 0 ;      
	END_IF; 

END_FUNCTION_BLOCK
