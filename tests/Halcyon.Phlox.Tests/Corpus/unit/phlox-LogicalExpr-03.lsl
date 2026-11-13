
                        integer test() {
                            string input;
                            list cats = llCSV2List(input);
                            integer len = llGetListLength(cats);
                            if(llListFindList(cats, ["all"]) != -1) return TRUE;
                            else return FALSE;
                        }

                        default { state_entry() {} }